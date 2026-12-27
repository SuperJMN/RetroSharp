namespace RetroSharp.Sdk.Portable2D.MegaDrive;

internal sealed record VdpStrip(byte[] Map, int Rows, int Bottom, int Step);
internal sealed record VdpArt(byte[] Tiles, byte[] Colors, int Entries, VdpStrip? Strip = null, VdpWindow? Window = null, byte[]? Room = null);
internal sealed record VdpWindow(int Top, int Cells, int Blank);
internal sealed record VdpPiece(int X, int Y, int MirroredX, int MirroredY, int Columns, int Rows, int Tile);
