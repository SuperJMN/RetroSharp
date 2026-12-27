# A board drawn by a source library

Sample Layer: `target-intrinsic`

Build the project from the repository root with no bundled libraries.

```sh
retrosharp --target gb --no-default-libraries samples/hardware-board/board.retrosharp.json
```

Choose `gb`, `nes`, `sms`, `gg` or `md`. The screen shows a four-cell checkerboard
and a sprite. Hold Right to move the sprite to the right and release it to return.

The project imports `Tiny.Board` from `lib`. Its source chooses palette bytes
and translates the screen position to the machine’s sprite coordinates.
It uses built-in patterns 1 and 2, pad bit 4 and the physical frame wait.
The four cells use coordinates in the machine’s 32-column background map.
