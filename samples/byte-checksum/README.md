# Byte checksum

Sample Layer: `target-acceptance`

Build with `retrosharp --target md --symbols-out samples/byte-checksum/checksum.sym samples/byte-checksum/checksum.rcs`.
Load `samples/byte-checksum/checksum.gen` and `checksum.sym` in the Mega Drive debugger. The program leaves
the display off. It fills a packet with 31, 32, 33 and 34, rotates the running
sum left one bit before adding each byte, and leaves 221 in `result`.
