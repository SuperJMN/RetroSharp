namespace RetroSharp.AI.Host.Tests;

using System.Text;

internal sealed class FakeAIHostClock : IAIHostClock
{
    public DateTimeOffset CurrentTime { get; private set; } = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    public List<TimeSpan> RecordedDelays { get; } = [];

    public Action<TimeSpan>? OnDelay { get; set; }

    public DateTimeOffset UtcNow => CurrentTime;

    public void Advance(TimeSpan delta) => CurrentTime += delta;

    public ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RecordedDelays.Add(delay);
        CurrentTime += delay;
        OnDelay?.Invoke(delay);
        return ValueTask.CompletedTask;
    }
}

internal static class TestFixtures
{
    public const ushort MailboxAddress = 0xC000;

    // A TCP port nothing listens on now.
    public static int FreeTcpPort()
    {
        using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        return ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
    }

    // The change list of the Ember manifest's world section, its count then 25 entries of column, row and tile.
    public const ushort TileChangesAddress = 0xD000;

    // The collectible bits of the Ember manifest's world section (#4308).
    public const ushort CollectiblesAddress = 0xD080;

    // The scenes' memory of the Ember manifest's world section: a byte for the cell at column 12 of row 10 of the village,
    // then one for the same cell of the mill, a second scene drawn from the village's map.
    public const ushort MemoryAddress = 0xD200;
    public const ushort BuildId = 0x4215;

    // 57-byte contiguous mailbox layout matching sdk/RetroSharp.AI/src/ai.rcs
    public const ushort MagicAddress = 0xC000;
    public const ushort ProtocolVersionAddress = 0xC001;
    public const ushort BuildIdAddress = 0xC002;
    public const ushort TickAddress = 0xC004;
    public const ushort ConnectedAddress = 0xC006;
    public const ushort BusyAddress = 0xC007;
    public const ushort AppliedCmdSeqAddress = 0xC008;
    public const ushort CmdResultAddress = 0xC009;
    public const ushort HostHeartbeatAddress = 0xC00A;
    public const ushort CmdSeqAddress = 0xC00B;
    public const ushort CmdActionIdAddress = 0xC00C;
    public const ushort CmdArgsBaseAddress = 0xC00D;
    public const ushort EventHeadAddress = 0xC01D;
    public const ushort EventBufferAddress = 0xC01E;
    public const ushort HostGameAddress = 0xC036;
    public const ushort HostGameEventAddress = 0xC038;

    // #4214 contiguous SPSC AIDialogueMailbox (default 3x18 layout: 104 bytes at 0xC040..0xC0A7)
    public const int DefaultCols = 18;
    public const int DefaultDlgRows = 3;
    public const int DlgHeaderBytes = 13;
    public const ushort DlgMailboxAddress = 0xC040;
    public const int DlgMailboxSize = DlgHeaderBytes + ((DefaultDlgRows + 2) * DefaultCols) + 1;
    public const ushort DlgStateAddress = DlgMailboxAddress + 0;
    public const ushort DlgReqSeqAddress = DlgMailboxAddress + 1;
    public const ushort DlgReqKindAddress = DlgMailboxAddress + 2;
    public const ushort DlgReqArgAddress = DlgMailboxAddress + 3;
    public const ushort DlgAckRespSeqAddress = DlgMailboxAddress + 4;
    public const ushort DlgAckProactiveSeqAddress = DlgMailboxAddress + 5;
    public const ushort DlgProactiveResultAddress = DlgMailboxAddress + 6;
    public const ushort DlgRespSeqAddress = DlgMailboxAddress + 7;
    public const ushort DlgProactiveSeqAddress = DlgMailboxAddress + 8;
    public const ushort DlgViewKindAddress = DlgMailboxAddress + 9;
    public const ushort DlgPageIndexAddress = DlgMailboxAddress + 10;
    public const ushort DlgPageCountAddress = DlgMailboxAddress + 11;
    public const ushort DlgOptionCountAddress = DlgMailboxAddress + 12;
    public const ushort DlgRow0Address = DlgMailboxAddress + DlgHeaderBytes;
    public const ushort DlgRow1Address = DlgRow0Address + DefaultCols;
    public const ushort DlgRow2Address = DlgRow1Address + DefaultCols;
    public const ushort DlgSaid0Address = DlgRow0Address + (DefaultDlgRows * DefaultCols);
    public const ushort DlgSaid1Address = DlgSaid0Address + DefaultCols;
    public const ushort DlgSaidOptionAddress = DlgSaid1Address + DefaultCols;

    // Contiguous SPSC AIBarkMailbox (default 60-char layout: 64 bytes at 0xC140..0xC17F)
    public const int DefaultBarkMaxChars = 60;
    public const int BarkHeaderBytes = 4;
    public const ushort BarkMailboxAddress = 0xC140;
    public const int BarkMailboxSize = BarkHeaderBytes + DefaultBarkMaxChars;
    public const ushort BarkAppliedSeqAddress = BarkMailboxAddress + 0;
    public const ushort BarkFramesAddress = BarkMailboxAddress + 1;
    public const ushort BarkSeqAddress = BarkMailboxAddress + 2;
    public const ushort BarkDurationAddress = BarkMailboxAddress + 3;
    public const ushort BarkTextAddress = BarkMailboxAddress + BarkHeaderBytes;

    // Exposed resources: hero struct (0xC100), foes ActorSlots SoA (0xC120..)
    public const ushort HeroXAddress = 0xC100;
    public const ushort HeroYAddress = 0xC102;
    public const ushort HeroHpAddress = 0xC104;
    public const ushort HeroDeltaAddress = 0xC105;
    public const ushort HeroScoreAddress = 0xC106;
    public const ushort HeroAliveAddress = 0xC108;
    public const ushort HeroFacingAddress = 0xC109;
    public const ushort HeroMoodAddress = 0xC10A;

    // Perception (AI.ExposePlayer's room, AI.ExposeCompanion's position and room); the player's x and y are the hero's.
    public const ushort PlayerRoomAddress = 0xC0C0;
    public const ushort PlayerFacingAddress = 0xC0C1;
    public const ushort CompanionXAddress = 0xC0C2;
    public const ushort CompanionYAddress = 0xC0C4;
    public const ushort CompanionRoomAddress = 0xC0C6;

    // SoA foes[3]: tags at 0xC120 (stride 1), slime.x at 0xC124 (stride 2), slime.hp at 0xC12A (stride 1), bat.speed at 0xC12D (stride 1)
    public const ushort FoesTagBase = 0xC120;
    public const ushort FoesSlimeXBase = 0xC124;
    public const ushort FoesSlimeHpBase = 0xC12A;
    public const ushort FoesBatSpeedBase = 0xC12D;

    // Second memory region for verifying no cross-region coalescing
    public const ushort SecondaryRegionCounterAddress = 0xA000;

    public static string FullManifestJson(
        bool includeUi = true,
        string target = "gb",
        ushort regionBusStart = 0xC000,
        byte viewSwapCode = 3,
        byte pageViewCode = 0,
        byte menuViewCode = 1,
        byte viewSwapMenuArg = 255,
        int cols = 18,
        int rows = 3,
        int? optionChars = null,
        int? barkMaxChars = null,
        ushort? dlgMailboxAddress = null,
        ushort? barkMailboxAddress = null)
    {
        var delta = regionBusStart - 0xC000;
        ushort A(ushort gbAddr) => unchecked((ushort)(gbAddr + delta));

        var dlgBase = dlgMailboxAddress ?? DlgMailboxAddress;
        ushort DlgField(ushort defaultAddr) => A((ushort)(dlgBase + (defaultAddr - DlgMailboxAddress)));
        var dlgFirstRow = (ushort)(dlgBase + DlgHeaderBytes);
        var dlgRowAddrs = Enumerable.Range(0, rows).Select(r => A((ushort)(dlgFirstRow + (r * cols)))).ToArray();
        var dlgSaid0 = (ushort)(dlgFirstRow + (rows * cols));
        var dlgSaid1 = (ushort)(dlgSaid0 + cols);
        var dlgSaidOption = (ushort)(dlgSaid1 + cols);
        var dlgMailboxSize = DlgHeaderBytes + ((rows + 2) * cols) + 1;
        var dlgOptionChars = optionChars ?? (rows >= 6 ? cols * 2 : cols - 1);

        var barkBase = barkMailboxAddress ?? BarkMailboxAddress;
        ushort BarkField(ushort defaultAddr) => A((ushort)(barkBase + (defaultAddr - BarkMailboxAddress)));
        var resolvedBarkMaxChars = barkMaxChars ?? DefaultBarkMaxChars;
        var barkMailboxSize = BarkHeaderBytes + resolvedBarkMaxChars;

        var uiSection = includeUi
            ? $$"""
              ,
              "ui": {
                "dialogue": {
                  "mailboxAddress": {{A(dlgBase)}},
                  "mailboxSize": {{dlgMailboxSize}},
                  "region": "WRAM",
                  "cols": {{cols}},
                  "rows": {{rows}},
                  "maxOptions": 3,
                  "optionChars": {{dlgOptionChars}},
                  "font": "Ui",
                  "characters": "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:> ",
                  "states": { "closed": 0, "waitingAI": 1, "showingPage": 2, "choosingOption": 3, "typing": 4 },
                  "requestKinds": { "none": 0, "talk": 1, "said": 2, "viewSwap": {{viewSwapCode}}, "viewSwapMenuArg": {{viewSwapMenuArg}} },
                  "viewKinds": { "page": {{pageViewCode}}, "menu": {{menuViewCode}} },
                  "proactiveResultCodes": { "none": 0, "opened": 1, "rejectedBusy": 2, "superseded": 3 },
                  "fields": {
                    "state": {{DlgField(DlgStateAddress)}},
                    "reqSeq": {{DlgField(DlgReqSeqAddress)}},
                    "reqKind": {{DlgField(DlgReqKindAddress)}},
                    "reqArg": {{DlgField(DlgReqArgAddress)}},
                    "ackRespSeq": {{DlgField(DlgAckRespSeqAddress)}},
                    "ackProactiveSeq": {{DlgField(DlgAckProactiveSeqAddress)}},
                    "proactiveResult": {{DlgField(DlgProactiveResultAddress)}},
                    "respSeq": {{DlgField(DlgRespSeqAddress)}},
                    "proactiveSeq": {{DlgField(DlgProactiveSeqAddress)}},
                    "viewKind": {{DlgField(DlgViewKindAddress)}},
                    "pageIndex": {{DlgField(DlgPageIndexAddress)}},
                    "pageCount": {{DlgField(DlgPageCountAddress)}},
                    "optionCount": {{DlgField(DlgOptionCountAddress)}},
                    "saidOption": {{A(dlgSaidOption)}},
                    "rows": [{{string.Join(", ", dlgRowAddrs)}}],
                    "said": [{{A(dlgSaid0)}}, {{A(dlgSaid1)}}]
                  }
                },
                "bark": {
                  "mailboxAddress": {{A(barkBase)}},
                  "mailboxSize": {{barkMailboxSize}},
                  "region": "WRAM",
                  "cols": {{cols}},
                  "maxChars": {{resolvedBarkMaxChars}},
                  "hudRow": 1,
                  "font": "Ui",
                  "characters": "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:> ",
                  "fields": {
                    "appliedBarkSeq": {{BarkField(BarkAppliedSeqAddress)}},
                    "barkFrames": {{BarkField(BarkFramesAddress)}},
                    "barkSeq": {{BarkField(BarkSeqAddress)}},
                    "barkDuration": {{BarkField(BarkDurationAddress)}},
                    "barkText": {{BarkField(BarkTextAddress)}}
                  }
                }
              }
              """
            : string.Empty;

        return $$"""
        {
          "schemaVersion": "1.0",
          "target": "{{target}}",
          "romFileName": "ember.{{target}}",
          "viewport": { "width": 160, "height": 144 },
          "endianness": "little",
          "addressSpace": {
            "widthBits": 16,
            "regions": [
              { "name": "WRAM", "busStart": {{regionBusStart}}, "busStartHex": "0x{{regionBusStart:X4}}", "size": 8192 },
              { "name": "SRAM", "busStart": 40960, "busStartHex": "0xA000", "size": 2048 }
            ]
          },
          "protocol": {
            "magic": 161,
            "protocolVersion": 1,
            "buildId": {{BuildId}},
            "mailboxAddress": {{A(MailboxAddress)}},
            "mailboxSize": 57,
            "region": "WRAM",
            "heartbeatTimeoutFrames": 180,
            "cmdResultCodes": {
              "none": 0,
              "applied": 1,
              "rejectedBusy": 2,
              "rejectedInvalid": 3
            },
            "fields": {
              "magic": {{A(MagicAddress)}},
              "protocolVersion": {{A(ProtocolVersionAddress)}},
              "buildId": {{A(BuildIdAddress)}},
              "tick": {{A(TickAddress)}},
              "connected": {{A(ConnectedAddress)}},
              "busy": {{A(BusyAddress)}},
              "appliedCmdSeq": {{A(AppliedCmdSeqAddress)}},
              "cmdResult": {{A(CmdResultAddress)}},
              "hostHeartbeat": {{A(HostHeartbeatAddress)}},
              "cmdSeq": {{A(CmdSeqAddress)}},
              "cmdActionId": {{A(CmdActionIdAddress)}},
              "cmdArgsBase": {{A(CmdArgsBaseAddress)}},
              "cmdArgsCapacity": 16,
              "eventHead": {{A(EventHeadAddress)}},
              "eventCapacity": 8,
              "eventStride": 3,
              "eventBuffer": {{A(EventBufferAddress)}},
              "hostGame": {{A(HostGameAddress)}},
              "hostGameEvent": {{A(HostGameEventAddress)}}
            }
          },
          "resources": [
            {
              "name": "hero",
              "readOnly": true,
              "storage": {
                "kind": "struct",
                "type": "HeroState",
                "region": "WRAM",
                "address": {{A(HeroXAddress)}},
                "size": 12,
                "fields": [
                  {
                    "name": "pos",
                    "storage": {
                      "kind": "struct",
                      "type": "Pos",
                      "region": "WRAM",
                      "address": {{A(HeroXAddress)}},
                      "size": 4,
                      "fields": [
                        { "name": "x", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{A(HeroXAddress)}}, "size": 2 } },
                        { "name": "y", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{A(HeroYAddress)}}, "size": 2 } }
                      ]
                    }
                  },
                  { "name": "hp", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{A(HeroHpAddress)}}, "size": 1 } },
                  { "name": "delta", "storage": { "kind": "scalar", "type": "i8", "wireType": "i8", "region": "WRAM", "address": {{A(HeroDeltaAddress)}}, "size": 1 } },
                  { "name": "score", "storage": { "kind": "scalar", "type": "u16", "wireType": "u16", "region": "WRAM", "address": {{A(HeroScoreAddress)}}, "size": 2 } },
                  { "name": "alive", "storage": { "kind": "scalar", "type": "bool", "wireType": "bool", "region": "WRAM", "address": {{A(HeroAliveAddress)}}, "size": 1 } },
                  {
                    "name": "facing",
                    "storage": {
                      "kind": "scalar",
                      "type": "Dir",
                      "wireType": "u8",
                      "region": "WRAM",
                      "address": {{A(HeroFacingAddress)}},
                      "size": 1,
                      "enumValues": { "0": "North", "1": "East", "2": "South", "3": "West" }
                    }
                  },
                  {
                    "name": "mood",
                    "storage": {
                      "kind": "scalar",
                      "type": "Mood",
                      "wireType": "i16",
                      "region": "WRAM",
                      "address": {{A(HeroMoodAddress)}},
                      "size": 2,
                      "enumValues": { "-1": "Angry", "0": "Calm", "300": "Fierce" }
                    }
                  }
                ]
              }
            },
            {
              "name": "foes",
              "readOnly": true,
              "storage": {
                "kind": "struct",
                "type": "ActorSlots<Foe, 3>",
                "region": "WRAM",
                "size": 15,
                "fields": [
                  {
                    "name": "slots",
                    "storage": {
                      "kind": "array",
                      "type": "Foe[3]",
                      "region": "WRAM",
                      "size": 15,
                      "length": 3,
                      "element": {
                        "kind": "union",
                        "type": "Foe",
                        "region": "WRAM",
                        "address": {{A(FoesTagBase)}},
                        "size": 5,
                        "length": 3,
                        "stride": 1,
                        "tag": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{A(FoesTagBase)}}, "size": 1, "length": 3, "stride": 1 },
                        "cases": [
                          {
                            "tag": 0,
                            "type": "EmptyFoe",
                            "storage": { "kind": "struct", "type": "EmptyFoe", "size": 0, "length": 3, "fields": [] }
                          },
                          {
                            "tag": 1,
                            "type": "Slime",
                            "storage": {
                              "kind": "struct",
                              "type": "Slime",
                              "region": "WRAM",
                              "size": 3,
                              "length": 3,
                              "fields": [
                                { "name": "x", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{A(FoesSlimeXBase)}}, "size": 2, "length": 3, "stride": 2 } },
                                { "name": "hp", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{A(FoesSlimeHpBase)}}, "size": 1, "length": 3, "stride": 1 } }
                              ]
                            }
                          },
                          {
                            "tag": 2,
                            "type": "Bat",
                            "storage": {
                              "kind": "struct",
                              "type": "Bat",
                              "region": "WRAM",
                              "size": 1,
                              "length": 3,
                              "fields": [
                                { "name": "speed", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{A(FoesBatSpeedBase)}}, "size": 1, "length": 3, "stride": 1 } }
                              ]
                            }
                          }
                        ]
                      }
                    }
                  }
                ]
              }
            },
            {
              "name": "sramCounter",
              "readOnly": true,
              "storage": {
                "kind": "scalar",
                "type": "u16",
                "wireType": "u16",
                "region": "SRAM",
                "address": {{SecondaryRegionCounterAddress}},
                "size": 2
              }
            }
          ],
          "actors": [
            {
              "name": "CompanionActions",
              "qualifiedName": "CompanionActions",
              "contextType": "GameContext",
              "tools": [
                {
                  "actionId": 1,
                  "name": "MoveTo",
                  "argsSize": 4,
                  "parameters": [
                    { "name": "tx", "type": "u8", "wireType": "u8", "offset": 0, "size": 1 },
                    { "name": "delta", "type": "i8", "wireType": "i8", "offset": 1, "size": 1 },
                    { "name": "sprint", "type": "bool", "wireType": "bool", "offset": 2, "size": 1 },
                    { "name": "dir", "type": "Dir", "wireType": "u8", "offset": 3, "size": 1, "enumValues": { "0": "North", "1": "East", "2": "South", "3": "West" } }
                  ]
                },
                {
                  "actionId": 2,
                  "name": "Cast",
                  "argsSize": 6,
                  "parameters": [
                    { "name": "target", "type": "u16", "wireType": "u16", "offset": 0, "size": 2 },
                    { "name": "offset", "type": "i16", "wireType": "i16", "offset": 2, "size": 2 },
                    { "name": "mood", "type": "Mood", "wireType": "i16", "offset": 4, "size": 2, "enumValues": { "-1": "Angry", "0": "Calm", "300": "Fierce" } }
                  ]
                }
              ]
            }
          ],
          "events": {
            "0": "None",
            "1": "HeroHurt",
            "2": "HeroDied",
            "3": "NewGame",
            "4": "ChestOpened"
          },
          "newGameEvents": ["3"],
          "assets": {
            "scenes": [
              { "name": "World", "path": "world.tmj", "value": 0 },
              { "name": "Entry", "path": "entry.tmj", "value": 1 }
            ],
            "fonts": [
              { "name": "Ui", "path": "font.png", "characters": "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:> " }
            ]
          },
          "prompts": [
            { "role": "companion", "kind": "inline", "text": "You are Pip, a helpful 8-bit companion." },
            { "role": "director", "kind": "file", "path": "prompts/director.md" }
          ]{{uiSection}}
        }
        """;
    }

    public static void InitializeValidMailbox(InMemoryEmulatorTransport ram, ushort tick = 10, byte appliedCmdSeq = 0, byte eventHead = 0, ushort? buildIdOverride = null)
    {
        ram.WriteByte(MagicAddress, 0xA1);
        ram.WriteByte(ProtocolVersionAddress, 1);
        ram.WriteUInt16(BuildIdAddress, buildIdOverride ?? BuildId);
        ram.WriteUInt16(TickAddress, tick);
        ram.WriteByte(ConnectedAddress, 1);
        ram.WriteByte(BusyAddress, 0);
        ram.WriteByte(AppliedCmdSeqAddress, appliedCmdSeq);
        ram.WriteByte(CmdResultAddress, 0);
        ram.WriteByte(HostHeartbeatAddress, 0);
        ram.WriteByte(CmdSeqAddress, appliedCmdSeq);
        ram.WriteByte(CmdActionIdAddress, 0);
        ram.WriteByte(EventHeadAddress, eventHead);
    }

    public static void EmitRomEvent(InMemoryEmulatorTransport ram, byte eventId, byte arg0 = 0, byte arg1 = 0)
    {
        var head = ram.ReadByte(EventHeadAddress);
        var slot = head & 7;
        var addr = (ushort)(EventBufferAddress + (slot * 3));
        ram.WriteByte(addr, eventId);
        ram.WriteByte((ushort)(addr + 1), arg0);
        ram.WriteByte((ushort)(addr + 2), arg1);
        ram.WriteByte(EventHeadAddress, unchecked((byte)(head + 1)));
    }

    /// <summary>Frames of a running game: its <c>AI.Poll</c> advances the tick once a frame, which a frozen game leaves where it is.</summary>
    public static void AdvanceTick(InMemoryEmulatorTransport ram, int frames = 1) =>
        ram.WriteUInt16(TickAddress, unchecked((ushort)(ram.ReadUInt16(TickAddress) + frames)));

    /// <summary>The 60 Hz game frames corresponding to <paramref name="time"/> (at least 1 for a positive delay).</summary>
    public static int FramesFor(TimeSpan time) =>
        time <= TimeSpan.Zero ? 0 : Math.Max(1, (int)Math.Round(time.TotalSeconds * AIGameSession.GameFramesPerSecond));

    /// <summary>The clock of a running 60 Hz game: each host delay runs the matching frames of it (<see cref="AdvanceTick"/>).</summary>
    public static FakeAIHostClock RunningGameClock(InMemoryEmulatorTransport ram) => new() { OnDelay = delay => AdvanceTick(ram, FramesFor(delay)) };

    /// <summary>Time passes outside the host's delays, as while a client thinks, with the game running at 60 Hz.</summary>
    public static void Pass(FakeAIHostClock clock, InMemoryEmulatorTransport ram, TimeSpan time)
    {
        clock.Advance(time);
        AdvanceTick(ram, FramesFor(time));
    }

    public static string ReadAscii(InMemoryEmulatorTransport ram, ushort address, int length) =>
        Encoding.ASCII.GetString(ram.ReadBytes(address, length));

    public static InMemoryEmulatorTransport CreateInitializedRam(ushort tick = 10)
    {
        var ram = new InMemoryEmulatorTransport();
        InitializeValidMailbox(ram, tick: tick);
        return ram;
    }

    public static AIManifest LoadEmberManifest(
        bool includeDialogue = true,
        bool includeBark = true,
        string extraActorsJson = "",
        bool includePerception = false,
        bool includeWorld = false,
        bool includeFacing = false,
        (ushort Address, int VillageId)? activeScene = null,
        bool includeMemory = false,
        bool includeCollectibles = false,
        bool includeScreen = false)
    {
        // With the screen (#4459), the console's video memory makes a look's picture: the camera's words in high RAM.
        var screenSection = includeScreen
            ? """
              ,
              "screen": {
                "camera": {
                  "kind": "struct", "type": "Screen.Camera", "size": 0,
                  "fields": [
                    { "name": "x", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "address": 65422, "size": 2 } },
                    { "name": "y", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "address": 65430, "size": 2 } }
                  ]
                }
              }
              """
            : string.Empty;
        var uiParts = new List<string>();
        if (includeDialogue)
        {
            uiParts.Add($$"""
                "dialogue": {
                  "mailboxAddress": {{DlgMailboxAddress}},
                  "mailboxSize": {{DlgMailboxSize}},
                  "region": "WRAM",
                  "cols": 18,
                  "rows": 3,
                  "maxOptions": 3,
                  "optionChars": 17,
                  "font": "Ui",
                  "characters": "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:> ",
                  "states": { "closed": 0, "waitingAI": 1, "showingPage": 2, "choosingOption": 3, "typing": 4 },
                  "requestKinds": { "none": 0, "talk": 1, "said": 2, "viewSwap": 3, "viewSwapMenuArg": 255 },
                  "viewKinds": { "page": 0, "menu": 1 },
                  "proactiveResultCodes": { "none": 0, "opened": 1, "rejectedBusy": 2, "superseded": 3 },
                  "fields": {
                    "state": {{DlgStateAddress}},
                    "reqSeq": {{DlgReqSeqAddress}},
                    "reqKind": {{DlgReqKindAddress}},
                    "reqArg": {{DlgReqArgAddress}},
                    "ackRespSeq": {{DlgAckRespSeqAddress}},
                    "ackProactiveSeq": {{DlgAckProactiveSeqAddress}},
                    "proactiveResult": {{DlgProactiveResultAddress}},
                    "respSeq": {{DlgRespSeqAddress}},
                    "proactiveSeq": {{DlgProactiveSeqAddress}},
                    "viewKind": {{DlgViewKindAddress}},
                    "pageIndex": {{DlgPageIndexAddress}},
                    "pageCount": {{DlgPageCountAddress}},
                    "optionCount": {{DlgOptionCountAddress}},
                    "saidOption": {{DlgSaidOptionAddress}},
                    "rows": [{{DlgRow0Address}}, {{DlgRow1Address}}, {{DlgRow2Address}}],
                    "said": [{{DlgSaid0Address}}, {{DlgSaid1Address}}]
                  }
                }
                """);
        }

        if (includeBark)
        {
            uiParts.Add($$"""
                "bark": {
                  "mailboxAddress": {{BarkMailboxAddress}},
                  "mailboxSize": {{BarkMailboxSize}},
                  "region": "WRAM",
                  "cols": 18,
                  "maxChars": {{DefaultBarkMaxChars}},
                  "hudRow": 1,
                  "font": "Ui",
                  "characters": "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:> ",
                  "fields": {
                    "appliedBarkSeq": {{BarkAppliedSeqAddress}},
                    "barkFrames": {{BarkFramesAddress}},
                    "barkSeq": {{BarkSeqAddress}},
                    "barkDuration": {{BarkDurationAddress}},
                    "barkText": {{BarkTextAddress}}
                  }
                }
                """);
        }

        var uiSection = uiParts.Count > 0 ? ",\n\"ui\": {\n" + string.Join(",\n", uiParts) + "\n}" : string.Empty;
        // AI.ExposePlayerFacing: a 16-pixel hero whose facing enum lists its directions as Emberwick's does.
        var facing = includeFacing
            ? $$"""
                  ,
                  "facing": {
                    "storage": { "kind": "scalar", "type": "Facing", "wireType": "u8", "region": "WRAM", "address": {{PlayerFacingAddress}}, "size": 1, "enumValues": { "0": "Down", "1": "Up", "2": "Right", "3": "Left" } },
                    "width": 16,
                    "height": 16
                  }
              """
            : string.Empty;
        var perceptionSection = includePerception
            ? $$"""
              ,
              "perception": {
                "player": {
                  "x": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{HeroXAddress}}, "size": 2 },
                  "y": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{HeroYAddress}}, "size": 2 },
                  "room": { "kind": "scalar", "type": "SceneAsset", "wireType": "u8", "region": "WRAM", "address": {{PlayerRoomAddress}}, "size": 1 }{{facing}}
                },
                "companion": {
                  "x": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{CompanionXAddress}}, "size": 2 },
                  "y": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{CompanionYAddress}}, "size": 2 },
                  "room": { "kind": "scalar", "type": "SceneAsset", "wireType": "u8", "region": "WRAM", "address": {{CompanionRoomAddress}}, "size": 1 }
                }
              }
              """
            : string.Empty;

        // The village's change list (#4280): one scene, always active, whose game draws a house with Scene.SetTile; the
        // village is drawn from its ground layer, from its first row, and its tileset's tile 3 is the house, tile 4 a rock,
        // tile 5 a well.
        var villageTiles = includeWorld ? """, "tiles": { "layer": "ground", "firstRow": 0, "named": { "house": 4, "pond": 2, "rock": 5, "well": 6 } }""" : string.Empty;
        // With the memory (#4307), the mill, the scene of value 1, drawn from the village's map, which the game leaves.
        var mill = includeMemory ? $$""", { "name": "Mill", "path": "maps/village.tmj", "value": 1{{villageTiles}} }""" : string.Empty;
        (string, int)[] sceneIds = activeScene is var (_, villageId) ? includeMemory ? [("Village", villageId), ("Mill", villageId + 1)] : [("Village", villageId)] : [];
        var memorySection = includeMemory
            ? $$"""
              ,
              "memory": {{MemoryJson(MemoryAddress, ["house"], ("Village", 0, 12, 10), ("Mill", 1, 12, 10))}}
              """
            : string.Empty;
        // With collectibles (#4308), the village holds two Coins, at column 12 of row 10 and column 5 of row 5, each
        // collected into the pond, whose bits are the first two of the byte at CollectiblesAddress.
        // With the memory's mill too, the mill holds a Coin at column 3 of row 3, whose bit is the first, as the village's
        // first Coin's: the bits are the active scene's.
        var villageScene = activeScene is var (_, village) ? ("Village", village) : ((string, int)?)null;
        ((string, int)?, int, int, string, int)[] coins = includeMemory && activeScene is var (_, villageAgain)
            ? [(villageScene, 12, 10, "pond", 0), (villageScene, 5, 5, "pond", 1), (("Mill", villageAgain + 1), 3, 3, "pond", 0)]
            : [(villageScene, 12, 10, "pond", 0), (villageScene, 5, 5, "pond", 1)];
        var collectiblesSection = includeCollectibles
            ? $$"""
              ,
              "collectibles": {{CollectiblesJson(CollectiblesAddress, coins)}}
              """
            : string.Empty;
        var activeSceneSection = activeScene is var (sceneAddress, _)
            ? $$"""
              ,
              "activeScene": {{ActiveSceneJson(sceneAddress, sceneIds)}}
              """
            : string.Empty;
        var worldSection = includeWorld
            ? $$"""
              ,
              "world": {
                "tileChanges": {{TileChangesJson(TileChangesAddress, ["house", "pond", "rock", "well"])}}{{memorySection}}{{collectiblesSection}}{{activeSceneSection}}
              }
              """
            : string.Empty;

        var json = $$"""
        {
          "schemaVersion": "1.0",
          "target": "gb",
          "romFileName": "ember.gb",
          "viewport": { "width": 160, "height": 144 },
          "endianness": "little",
          "addressSpace": {
            "widthBits": 16,
            "regions": [
              { "name": "WRAM", "busStart": 49152, "busStartHex": "0xC000", "size": 8192 }
            ]
          },
          "protocol": {
            "magic": 161,
            "protocolVersion": 1,
            "buildId": {{BuildId}},
            "mailboxAddress": {{MailboxAddress}},
            "mailboxSize": 57,
            "region": "WRAM",
            "heartbeatTimeoutFrames": 180,
            "cmdResultCodes": {
              "none": 0,
              "applied": 1,
              "rejectedBusy": 2,
              "rejectedInvalid": 3
            },
            "fields": {
              "magic": {{MagicAddress}},
              "protocolVersion": {{ProtocolVersionAddress}},
              "buildId": {{BuildIdAddress}},
              "tick": {{TickAddress}},
              "connected": {{ConnectedAddress}},
              "busy": {{BusyAddress}},
              "appliedCmdSeq": {{AppliedCmdSeqAddress}},
              "cmdResult": {{CmdResultAddress}},
              "hostHeartbeat": {{HostHeartbeatAddress}},
              "cmdSeq": {{CmdSeqAddress}},
              "cmdActionId": {{CmdActionIdAddress}},
              "cmdArgsBase": {{CmdArgsBaseAddress}},
              "cmdArgsCapacity": 16,
              "eventHead": {{EventHeadAddress}},
              "eventCapacity": 8,
              "eventStride": 3,
              "eventBuffer": {{EventBufferAddress}},
              "hostGame": {{HostGameAddress}},
              "hostGameEvent": {{HostGameEventAddress}}
            }
          },
          "resources": [
            {
              "name": "hero",
              "readOnly": true,
              "storage": {
                "kind": "struct",
                "type": "HeroState",
                "region": "WRAM",
                "address": {{HeroXAddress}},
                "size": 6,
                "fields": [
                  { "name": "x", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{HeroXAddress}}, "size": 2 } },
                  { "name": "y", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{HeroYAddress}}, "size": 2 } },
                  { "name": "hp", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{HeroHpAddress}}, "size": 1 } },
                  {
                    "name": "facing",
                    "storage": {
                      "kind": "scalar",
                      "type": "Dir",
                      "wireType": "u8",
                      "region": "WRAM",
                      "address": {{HeroFacingAddress}},
                      "size": 1,
                      "enumValues": { "0": "North", "1": "East", "2": "South", "3": "West" }
                    }
                  }
                ]
              }
            },
            {
              "name": "foes",
              "readOnly": true,
              "storage": {
                "kind": "struct",
                "type": "ActorSlots<Foe, 3>",
                "region": "WRAM",
                "size": 15,
                "fields": [
                  {
                    "name": "slots",
                    "storage": {
                      "kind": "array",
                      "type": "Foe[3]",
                      "region": "WRAM",
                      "size": 15,
                      "length": 3,
                      "element": {
                        "kind": "union",
                        "type": "Foe",
                        "region": "WRAM",
                        "address": {{FoesTagBase}},
                        "size": 5,
                        "length": 3,
                        "stride": 1,
                        "tag": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{FoesTagBase}}, "size": 1, "length": 3, "stride": 1 },
                        "cases": [
                          { "tag": 0, "type": "EmptyFoe", "storage": { "kind": "struct", "type": "EmptyFoe", "size": 0, "length": 3, "fields": [] } },
                          {
                            "tag": 1,
                            "type": "Slime",
                            "storage": {
                              "kind": "struct",
                              "type": "Slime",
                              "region": "WRAM",
                              "size": 3,
                              "length": 3,
                              "fields": [
                                { "name": "x", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{FoesSlimeXBase}}, "size": 2, "length": 3, "stride": 2 } },
                                { "name": "hp", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{FoesSlimeHpBase}}, "size": 1, "length": 3, "stride": 1 } }
                              ]
                            }
                          },
                          {
                            "tag": 2,
                            "type": "Bat",
                            "storage": {
                              "kind": "struct",
                              "type": "Bat",
                              "region": "WRAM",
                              "size": 1,
                              "length": 3,
                              "fields": [
                                { "name": "speed", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{FoesBatSpeedBase}}, "size": 1, "length": 3, "stride": 1 } }
                              ]
                            }
                          }
                        ]
                      }
                    }
                  }
                ]
              }
            }
          ],
          "actors": [
            {
              "name": "CompanionActions",
              "qualifiedName": "Ember.CompanionActions",
              "contextType": "GameContext",
              "tools": [
                {
                  "actionId": 1,
                  "name": "MoveTo",
                  "argsSize": 4,
                  "parameters": [
                    { "name": "tx", "type": "u8", "wireType": "u8", "offset": 0, "size": 1 },
                    { "name": "delta", "type": "i8", "wireType": "i8", "offset": 1, "size": 1 },
                    { "name": "sprint", "type": "bool", "wireType": "bool", "offset": 2, "size": 1 },
                    { "name": "dir", "type": "Dir", "wireType": "u8", "offset": 3, "size": 1, "enumValues": { "0": "North", "1": "East", "2": "South", "3": "West" } }
                  ]
                },
                {
                  "actionId": 2,
                  "name": "Follow",
                  "argsSize": 0,
                  "parameters": []
                }
              ]
            },
            {
              "name": "BossTactician",
              "qualifiedName": "Ember.BossTactician",
              "contextType": "GameContext",
              "tools": [
                {
                  "actionId": 3,
                  "name": "SetTactic",
                  "argsSize": 4,
                  "parameters": [
                    { "name": "aggression", "type": "u16", "wireType": "u16", "offset": 0, "size": 2 },
                    { "name": "bias", "type": "i16", "wireType": "i16", "offset": 2, "size": 2 }
                  ]
                }
              ]
            }{{extraActorsJson}}
          ],
          "events": {
            "0": "None",
            "1": "HeroHurt",
            "2": "HeroDied",
            "3": "NewGame",
            "4": "ChestOpened",
            "5": "Restart"
          },
          "newGameEvents": ["3", "5"],
          "assets": {
            "scenes": [
              { "name": "Village", "path": "maps/village.tmj", "value": 0{{villageTiles}} }{{mill}}
            ],
            "fonts": [
              { "name": "Ui", "path": "font.png", "characters": "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:> " }
            ]
          },
          "prompts": [
            { "role": "companion", "kind": "inline", "text": "You are Pip, a helpful 8-bit companion." },
            { "role": "story", "kind": "file", "path": "prompts/story.md" }
          ]{{uiSection}}{{perceptionSection}}{{worldSection}}{{screenSection}}
        }
        """;

        return AIManifestLoader.LoadFromJson(json);
    }

    /// <summary>
    /// A manifest's <c>world.tileChanges</c> (#4280), as the AI plugin renders Portable2D's change list: its count at
    /// <paramref name="address"/>, then 25 changes of a column, a row and a tile named by <paramref name="tiles"/>.
    /// </summary>
    public static string TileChangesJson(ushort address, IReadOnlyList<string> tiles)
    {
        string Byte(int at, string type = "u8", string? enumValues = null, bool inList = false) =>
            $$"""{ "kind": "scalar", "type": "{{type}}", "wireType": "u8", "region": "WRAM", "address": {{at}}, "size": 1{{(inList ? ", \"length\": 25, \"stride\": 3" : "")}}{{(enumValues is null ? "" : $", \"enumValues\": {{ {enumValues} }}")}} }""";
        var names = string.Join(", ", tiles.Select((tile, number) => $"\"{number}\": \"{tile}\""));
        return $$"""
            { "kind": "struct", "type": "Scene.SetTile", "region": "WRAM", "address": {{address}}, "size": 76, "fields": [
              { "name": "count", "storage": {{Byte(address)}} },
              { "name": "changes", "storage": { "kind": "array", "type": "TileChange[]", "region": "WRAM", "address": {{address + 1}}, "size": 75, "length": 25, "stride": 3,
                "element": { "kind": "struct", "type": "TileChange", "region": "WRAM", "address": {{address + 1}}, "size": 3, "length": 25, "stride": 3, "fields": [
                  { "name": "column", "storage": {{Byte(address + 1, inList: true)}} },
                  { "name": "row", "storage": {{Byte(address + 2, inList: true)}} },
                  { "name": "tile", "storage": {{Byte(address + 3, "TileName", names, inList: true)}} }
                ] } } }
            ] }
            """;
    }

    /// <summary>
    /// A manifest's <c>world.activeScene</c> (#4308), as the AI plugin renders Portable2D's active scene: the byte at
    /// <paramref name="address"/>, whose enum labels name each of <paramref name="ids"/> by its id.
    /// </summary>
    public static string ActiveSceneJson(ushort address, IReadOnlyList<(string Name, int Id)> ids) =>
        $$"""{ "kind": "scalar", "type": "SceneId", "wireType": "u8", "region": "WRAM", "address": {{address}}, "size": 1, "enumValues": { {{string.Join(", ", ids.Select(id => $"\"{id.Id}\": \"{id.Name}\""))}} } }""";

    /// <summary>
    /// A manifest's <c>world.collectibles</c> (#4308), as the AI plugin renders Portable2D's collectible bits: each of
    /// <paramref name="cells"/>, in order, with its scene (left out when null), column, row, kind (a Coin) and collected
    /// tile as constants, and the byte from <paramref name="address"/> that holds its bit, with the bit's mask.
    /// </summary>
    public static string CollectiblesJson(ushort address, params ((string Name, int Id)? Scene, int Column, int Row, string Collected, int Index)[] cells)
    {
        static string Constant(string type, int value, string? name = null) =>
            $$"""{ "kind": "constant", "type": "{{type}}", "value": {{value}}{{(name is null ? "" : $", \"enumValues\": {{ \"{value}\": \"{name}\" }}")}} }""";
        var fields = cells.Select((cell, index) => $$"""
            { "name": "{{index}}", "storage": { "kind": "struct", "type": "Collectible", "region": "WRAM", "address": {{address + (cell.Index / 8)}}, "size": 1, "fields": [
              {{(cell.Scene is var (scene, id) ? $$"""{ "name": "scene", "storage": {{Constant("SceneId", id, scene)}} },""" : string.Empty)}}
              { "name": "column", "storage": {{Constant("u8", cell.Column)}} },
              { "name": "row", "storage": {{Constant("u8", cell.Row)}} },
              { "name": "kind", "storage": {{Constant("TileKind", 1, "Coin")}} },
              { "name": "collected", "storage": {{Constant("TiledGid", 2, cell.Collected)}} },
              { "name": "taken", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{address + (cell.Index / 8)}}, "size": 1 } },
              { "name": "mask", "storage": {{Constant("u8", 1 << (cell.Index % 8))}} }
            ] } }
            """);
        return $$"""{ "kind": "struct", "type": "Scene.Collect", "region": "WRAM", "address": {{address}}, "size": {{(cells.Max(cell => cell.Index) / 8) + 1}}, "fields": [{{string.Join(", ", fields)}}] }""";
    }

    /// <summary>
    /// A manifest's <c>world.memory</c> (#4307), as the AI plugin renders Portable2D's scenes' memory: a byte from
    /// <paramref name="address"/> for each of <paramref name="cells"/>, in order, each with its scene, column and row as
    /// constants, and a tile whose values are each of <paramref name="tiles"/>' number plus 1.
    /// </summary>
    public static string MemoryJson(ushort address, IReadOnlyList<string> tiles, params (string Scene, int Value, int Column, int Row)[] cells)
    {
        static string Constant(string type, int value, string? name = null) =>
            $$"""{ "kind": "constant", "type": "{{type}}", "value": {{value}}{{(name is null ? "" : $", \"enumValues\": {{ \"{value}\": \"{name}\" }}")}} }""";
        var names = string.Join(", ", tiles.Select((tile, number) => $"\"{number + 1}\": \"{tile}\""));
        var fields = cells.Select((cell, index) => $$"""
            { "name": "{{index}}", "storage": { "kind": "struct", "type": "RememberedCell", "region": "WRAM", "address": {{address + index}}, "size": 1, "fields": [
              { "name": "scene", "storage": {{Constant("SceneAsset", cell.Value, cell.Scene)}} },
              { "name": "column", "storage": {{Constant("u16", cell.Column)}} },
              { "name": "row", "storage": {{Constant("u16", cell.Row)}} },
              { "name": "tile", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{address + index}}, "size": 1, "enumValues": { {{names}} } } }
            ] } }
            """);
        return $$"""{ "kind": "struct", "type": "Scene.Memory", "region": "WRAM", "address": {{address}}, "size": {{cells.Length}}, "fields": [{{string.Join(", ", fields)}}] }""";
    }

    /// <summary>
    /// Writes in <paramref name="directory"/> the files <see cref="FullManifestJson"/> names and, beside them, the manifest
    /// as <paramref name="manifestName"/>, whose path it returns: by default a game bundle (<see cref="AIGameBundle"/>).
    /// </summary>
    public static string WriteFullGame(string directory, string manifestName = AIGameBundle.ManifestFileName)
    {
        const string Map = """{ "width": 1, "height": 1, "tilewidth": 8, "tileheight": 8, "tilesets": [], "layers": [] }""";
        File.WriteAllText(Path.Combine(directory, "world.tmj"), Map);
        File.WriteAllText(Path.Combine(directory, "entry.tmj"), Map);
        File.WriteAllBytes(Path.Combine(directory, "font.png"), [0x89, 0x50, 0x4E, 0x47]);
        Directory.CreateDirectory(Path.Combine(directory, "prompts"));
        File.WriteAllText(Path.Combine(directory, "prompts", "director.md"), "Direct the story.");
        var manifestPath = Path.Combine(directory, manifestName);
        File.WriteAllText(manifestPath, FullManifestJson(includeUi: true));
        return manifestPath;
    }

    public static string CreateTempEmberAssetsDir()
    {
        var root = Path.Combine(Path.GetTempPath(), $"retrosharp-ai-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "maps"));
        Directory.CreateDirectory(Path.Combine(root, "tilesets"));
        Directory.CreateDirectory(Path.Combine(root, "prompts"));

        // The village's tileset classes its pond and its trees, and declares a house, a rock and a well no map of the world
        // draws; the well is notable.
        File.WriteAllText(
            Path.Combine(root, "tilesets", "village.tsj"),
            """
            {
              "type": "tileset",
              "name": "village",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 6,
              "columns": 6,
              "tiles": [
                { "id": 1, "type": "water" },
                { "id": 2, "type": "tree", "properties": [{ "name": "retrosharpCollision", "type": "string", "value": "Solid" }] },
                { "id": 3, "type": "house" },
                { "id": 4, "type": "rock" },
                { "id": 5, "type": "well", "properties": [{ "name": "notable", "type": "bool", "value": true }] }
              ]
            }
            """);

        File.WriteAllText(
            Path.Combine(root, "maps", "village.tmj"),
            $$"""
            {
              "width": 20,
              "height": 18,
              "tilewidth": 8,
              "tileheight": 8,
              "properties": [
                { "name": "region", "type": "string", "value": "Emberwick" }
              ],
              "tilesets": [{ "firstgid": 1, "source": "../tilesets/village.tsj" }],
              "layers": [
                {
                  "type": "tilelayer",
                  "name": "ground",
                  "width": 20,
                  "height": 18,
                  "data": [{{VillageGround()}}]
                },
                {
                  "type": "objectgroup",
                  "name": "Doors",
                  "objects": [
                    {
                      "id": 1,
                      "name": "NorthGate",
                      "type": "door",
                      "x": 64,
                      "y": 0,
                      "width": 16,
                      "height": 8,
                      "properties": [
                        { "name": "target", "type": "string", "value": "Forest" }
                      ]
                    }
                  ]
                }
              ]
            }
            """);

        File.WriteAllText(
            Path.Combine(root, "prompts", "story.md"),
            "Emberwick rests beside the Whispering Woods.");

        return root;
    }

    // The village's 20x18 cells of 8 pixels: grass (tile 0, no class), a pond of water over cells (2..4, 2..3), pixels
    // (16..40, 16..32), and a row of trees along the bottom, pixels y 136..144.
    private static string VillageGround()
    {
        var cells = new int[20 * 18];
        Array.Fill(cells, 1);
        for (var y = 2; y <= 3; y++)
        {
            for (var x = 2; x <= 4; x++)
            {
                cells[(y * 20) + x] = 2;
            }
        }

        for (var x = 0; x < 20; x++)
        {
            cells[(17 * 20) + x] = 3;
        }

        return string.Join(",", cells);
    }
}
