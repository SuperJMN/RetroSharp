using RetroSharp.Core;
using RetroSharp.NES.Lowering;

namespace RetroSharp.Sdk.Portable2D.NES;

/// <summary>
/// The ROM data of a NES program's audio, supplied through the public ROM data seam alone: its DPCM samples,
/// de-duplicated and largest first, as <see cref="NesRomDataPlacementKind.DpcmSample"/> blobs, and its music and
/// sound-effect streams as <see cref="NesRomDataPlacementKind.BankableR7"/> blobs, or, on an attempt that banks the
/// R7 data, linked into numbered R7 banks as <see cref="NesRomDataPlacementKind.R7Bank"/> segments. A stream's DMC
/// address registers follow the placed samples when it is built. It owns the labels of that data.
/// </summary>
internal static class NesAudioRomData
{
    internal static string MusicDataLabel(string name) => $"music_data_{name}";

    internal static string MusicSequenceBankTableLabel(string name) => $"music_sequence_banks_{name}";

    internal static string SoundEffectDataLabel(string name) => $"sfx_data_{name}";

    private static string DpcmSampleLabel(int index) => $"dpcm_sample_{index}";

    private static string SequenceSegmentLabel(int index) => $"audio_sequence_{index}";

    /// <summary>
    /// Submits the audio's blobs: on a pinned attempt (or mapper 0) the music, then the DPCM samples, then the sound
    /// effects, so that on mapper 0 the DMC window starts right after the music; on a banked attempt the DPCM samples,
    /// then the linked sequence segments. True when it submitted R7 bank segments, which the driver then plays banked.
    /// </summary>
    internal static bool Collect(Portable2DNesAudioAssets audio, NesRomDataContext context)
    {
        var romData = context.RomData;
        var music = audio.MusicAssetsInLoadOrder;
        var soundEffects = audio.SoundEffectAssetsInLoadOrder;
        var payloads = DpcmPayloads(music, soundEffects);
        var samples = payloads
            .Select((payload, index) => new NesRomDataBlob(
                DpcmSampleLabel(index),
                payload.Data,
                NesRomDataPlacementKind.DpcmSample,
                PlacementOwner(payload)))
            .ToArray();
        if (context.BanksR7Data)
        {
            AddAll(romData, samples);
            var linked = new Lazy<NesMusicSequencePlacement>(() => Link(audio, romData));
            var layout = NesMusicSequenceLinker.Link(music, soundEffects, bank => checked((byte)bank));
            for (var index = 0; index < layout.Segments.Count; index++)
            {
                var segment = layout.Segments[index];
                var segmentIndex = index;
                romData.Add(new NesRomDataBlob(
                    SequenceSegmentLabel(index),
                    segment.Bytes.Length,
                    Labels(SequenceSegmentLabel(index)),
                    _ => linked.Value.Segments[segmentIndex].Bytes,
                    NesRomDataPlacementKind.R7Bank,
                    $"{(segment.IsSoundEffect ? "sfx" : "music")}:sequence:{segment.AssetName}")
                {
                    R7Bank = $"audio:{segment.Bank}",
                    R7BankOffset = segment.BankOffset,
                });
            }

            return layout.Segments.Count != 0;
        }

        foreach (var asset in music)
        {
            romData.Add(new NesRomDataBlob(
                MusicDataLabel(asset.Name),
                asset.Data.Length,
                Labels(MusicDataLabel(asset.Name)),
                address => BuildMusic(asset, address, AddressRegisters(AddressRegisterMaps(payloads, romData), MusicDpcmAssetKey(asset.Name))),
                NesRomDataPlacementKind.BankableR7,
                $"pinned:bgm:{asset.Name}"));
        }

        AddAll(romData, samples);
        foreach (var asset in soundEffects)
        {
            romData.Add(new NesRomDataBlob(
                SoundEffectDataLabel(asset.Name),
                asset.Data.Length,
                Labels(SoundEffectDataLabel(asset.Name)),
                _ => PatchDpcmAddressRegisters(asset, AddressRegisters(AddressRegisterMaps(payloads, romData), SoundEffectDpcmAssetKey(asset.Name))),
                NesRomDataPlacementKind.BankableR7,
                $"pinned:sfx:{asset.Name}"));
        }

        return false;
    }

    /// <summary>
    /// The banked link of the music and sound effects, with their DMC address registers following the placed
    /// samples and each numbered bank resolved to the PRG bank its segments were placed in.
    /// </summary>
    internal static NesMusicSequencePlacement Link(Portable2DNesAudioAssets audio, INesRomDataAllocator romData)
    {
        var payloads = DpcmPayloads(audio.MusicAssetsInLoadOrder, audio.SoundEffectAssetsInLoadOrder);
        var addressRegisters = AddressRegisterMaps(payloads, romData);
        var music = audio.MusicAssetsInLoadOrder
            .Select(asset => asset with { Data = PatchDpcmAddressRegisters(asset, AddressRegisters(addressRegisters, MusicDpcmAssetKey(asset.Name))) })
            .ToArray();
        var soundEffects = audio.SoundEffectAssetsInLoadOrder
            .Select(asset => asset with { Data = PatchDpcmAddressRegisters(asset, AddressRegisters(addressRegisters, SoundEffectDpcmAssetKey(asset.Name))) })
            .ToArray();
        var firstSegmentOfBank = new Dictionary<int, int>();
        var layout = NesMusicSequenceLinker.Link(music, soundEffects, bank => checked((byte)bank));
        for (var index = 0; index < layout.Segments.Count; index++)
        {
            firstSegmentOfBank.TryAdd(layout.Segments[index].Bank, index);
        }

        return NesMusicSequenceLinker.Link(
            music,
            soundEffects,
            bank => romData.TryGetPlacement(SequenceSegmentLabel(firstSegmentOfBank[bank]), out var physicalBank, out _)
                ? checked((byte)physicalBank)
                : throw new InternalCompilerError($"NES audio sequence bank {bank} was linked before it was placed."));
    }

    internal static void EmitMusicSequenceBankTables(INesCodeBuilder builder, NesMusicSequencePlacement placement)
    {
        foreach (var asset in placement.Assets)
        {
            builder.Label(MusicSequenceBankTableLabel(asset.Name));
            builder.Emit(asset.OrderBanks.ToArray());
        }
    }

    private static void AddAll(INesRomDataAllocator romData, IEnumerable<NesRomDataBlob> blobs)
    {
        foreach (var blob in blobs)
        {
            romData.Add(blob);
        }
    }

    private static Dictionary<string, int> Labels(string label) =>
        new(StringComparer.Ordinal) { [label] = 0 };

    // The music stream at address: its header and order entries point into itself.
    private static byte[] BuildMusic(NesCompiledMusicAsset asset, ushort address, IReadOnlyDictionary<byte, byte> addressRegisters)
    {
        var data = PatchDpcmAddressRegisters(asset, addressRegisters);
        var bytes = new List<byte>(data.Length) { data[0] };
        AddAddress(bytes, address + asset.OrderStartOffset);
        AddAddress(bytes, address + asset.LoopOrderOffset);
        bytes.AddRange(data.Skip(5).Take(asset.OrderStartOffset - 5));
        foreach (var entry in asset.OrderEntries)
        {
            AddAddress(bytes, address + entry.BodyOffset);
            bytes.Add(entry.Wait);
        }

        bytes.AddRange([0, 0, 0]);
        if (bytes.Count != asset.Data.Length)
        {
            throw new InternalCompilerError($"NES music asset '{asset.Name}' built {bytes.Count} bytes, not its {asset.Data.Length}.");
        }

        return bytes.ToArray();
    }

    private static void AddAddress(List<byte> bytes, int address)
    {
        bytes.Add((byte)address);
        bytes.Add((byte)(address >> 8));
    }

    // Every distinct DPCM sample of the music and sound effects, largest first: the order they are placed in.
    private static IReadOnlyList<NesDpcmSamplePayload> DpcmPayloads(
        IReadOnlyList<NesCompiledMusicAsset> musicAssets,
        IReadOnlyList<NesCompiledSoundEffectAsset> soundEffectAssets)
    {
        var uniquePayloads = new List<NesDpcmSamplePayload>();
        foreach (var asset in musicAssets)
        {
            foreach (var block in asset.DpcmBlocks)
            {
                AddPayloadReference(uniquePayloads, new NesDpcmSampleReference(asset.Name, MusicDpcmAssetKey(asset.Name), block));
            }
        }

        foreach (var asset in soundEffectAssets)
        {
            foreach (var block in asset.DpcmBlocks)
            {
                AddPayloadReference(uniquePayloads, new NesDpcmSampleReference(asset.Name, SoundEffectDpcmAssetKey(asset.Name), block));
            }
        }

        return uniquePayloads.OrderByDescending(payload => payload.Data.Length).ToArray();
    }

    private static void AddPayloadReference(List<NesDpcmSamplePayload> uniquePayloads, NesDpcmSampleReference reference)
    {
        var existingIndex = uniquePayloads.FindIndex(candidate => candidate.Data.SequenceEqual(reference.Block.Data));
        if (existingIndex >= 0)
        {
            uniquePayloads[existingIndex].References.Add(reference);
            return;
        }

        uniquePayloads.Add(new NesDpcmSamplePayload(reference.Block.Data, [reference]));
    }

    private static string PlacementOwner(NesDpcmSamplePayload payload) =>
        string.Join(
            "+",
            payload.References.Select(reference => $"{reference.AssetName}@{reference.Block.SourceAddress:X4}"));

    // How each asset's DMC address registers follow the placed samples.
    private static Dictionary<string, Dictionary<byte, byte>> AddressRegisterMaps(
        IReadOnlyList<NesDpcmSamplePayload> payloads,
        INesRomDataAllocator romData)
    {
        var maps = new Dictionary<string, Dictionary<byte, byte>>(StringComparer.Ordinal);
        for (var index = 0; index < payloads.Count; index++)
        {
            if (!romData.TryGetPlacement(DpcmSampleLabel(index), out _, out var placementAddress))
            {
                throw new InternalCompilerError($"NES DPCM sample {index} was read before it was placed.");
            }

            foreach (var reference in payloads[index].References)
            {
                if (!maps.TryGetValue(reference.AssetKey, out var map))
                {
                    map = [];
                    maps.Add(reference.AssetKey, map);
                }

                AddDpcmAddressRegisterTranslations(
                    map,
                    reference.AssetName,
                    reference.Block.SourceAddress,
                    placementAddress,
                    reference.Block.Data.Length);
            }
        }

        return maps;
    }

    private static void AddDpcmAddressRegisterTranslations(
        Dictionary<byte, byte> addressRegisterMap,
        string assetName,
        ushort sourceAddress,
        ushort placementAddress,
        int byteCount)
    {
        for (var offset = 0; offset < byteCount; offset += 64)
        {
            var source = sourceAddress + offset;
            var target = placementAddress + offset;
            if (source > 0xFFC0 || target > 0xFFC0)
            {
                break;
            }

            var sourceRegister = (byte)((source - 0xC000) / 64);
            var targetRegister = (byte)((target - 0xC000) / 64);
            if (addressRegisterMap.TryGetValue(sourceRegister, out var existing) && existing != targetRegister)
            {
                throw new InternalCompilerError(
                    $"NES DPCM sample address register ${sourceRegister:X2} in asset '{assetName}' maps to conflicting relocated addresses.");
            }

            addressRegisterMap[sourceRegister] = targetRegister;
        }
    }

    private static IReadOnlyDictionary<byte, byte> AddressRegisters(
        IReadOnlyDictionary<string, Dictionary<byte, byte>> addressRegisterMaps,
        string assetKey) =>
        addressRegisterMaps.TryGetValue(assetKey, out var map) ? map : new Dictionary<byte, byte>();

    private static byte[] PatchDpcmAddressRegisters(
        NesCompiledSoundEffectAsset asset,
        IReadOnlyDictionary<byte, byte> addressRegisterMap)
    {
        if (addressRegisterMap.Count == 0)
        {
            return asset.Data;
        }

        var data = asset.Data.ToArray();
        var offset = 0;
        while (data[offset] != 0xFF)
        {
            var commandCount = data[offset++];
            for (var command = 0; command < commandCount; command++)
            {
                var registerOffset = data[offset];
                if (registerOffset == 0x12 && addressRegisterMap.TryGetValue(data[offset + 1], out var relocatedAddressRegister))
                {
                    data[offset + 1] = relocatedAddressRegister;
                }

                offset += 2;
            }
        }

        return data;
    }

    private static byte[] PatchDpcmAddressRegisters(
        NesCompiledMusicAsset asset,
        IReadOnlyDictionary<byte, byte> addressRegisterMap)
    {
        if (addressRegisterMap.Count == 0)
        {
            return asset.Data;
        }

        var data = asset.Data.ToArray();
        foreach (var bodyOffset in asset.OrderEntries.Select(entry => entry.BodyOffset).Distinct())
        {
            var commandCount = data[bodyOffset];
            var offset = bodyOffset + 1;
            for (var i = 0; i < commandCount; i++)
            {
                var registerOffset = data[offset];
                if (registerOffset == 0x12 && addressRegisterMap.TryGetValue(data[offset + 1], out var relocatedAddressRegister))
                {
                    data[offset + 1] = relocatedAddressRegister;
                }

                offset += 2;
            }
        }

        return data;
    }

    private static string MusicDpcmAssetKey(string name) => $"music:{name}";

    private static string SoundEffectDpcmAssetKey(string name) => $"sfx:{name}";
}

internal sealed record NesDpcmSamplePayload(byte[] Data, List<NesDpcmSampleReference> References);

internal readonly record struct NesDpcmSampleReference(string AssetName, string AssetKey, NesDpcmSampleBlock Block);
