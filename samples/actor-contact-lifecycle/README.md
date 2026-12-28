# Actor contact lifecycle

Sample Layer: `target-acceptance`

This focused cross-target canary shows a stomp step by step, without depending
on the editable runner. Two crawlers, the sample's own `Crawler` struct in an
`ActorSlots<Crawler, 2>` pool, overlap at (40, 40), and a probe box, the
player's, comes down on them on some frames and stays clear on others.

`Stomp.Capture(...)` runs every frame before the pool draws. It forgets the
last capture and records the first live crawler whose box the probe overlaps
with its bottom in the crawler's top 8 lines, through `Contact.SlotTouchesBox`.
The game decides whether a captured contact defeats, and consumes the capture
only as a direct condition:

```text
if (movingDown) {
    bool defeated = stomp.DefeatCaptured(ref enemies);
    if (defeated) {
        // bounce and sound remain game policy
    }
}
```

`DefeatCaptured` defeats the captured crawler unless it is already defeated, and
drops the capture either way, so a second call in the same frame defeats
nothing. The defeat timing is the crawler's own: `Defeat()` sets its health to
0, it draws its defeated frame, and on the third step after it frees its slot.
The game's own `state` of each crawler stays as it was.

The sample exposes authored counters for no contact, skipped authorization,
stale capture, first-slot defeat, consumed capture, preserved state, defeated
presentation, the three-step lifetime, and the freed slot.

The capture costs one byte, `stomp.captured`. Until #1440 this sample used the
V1 actor framework's `DrawAndCapturePlayerTop` and `DefeatCaptured` on an
`Actors.Pool` with a Walker definition; the capture and the defeat are now game
code over `ActorSlots` and `Contact`. The pool's `Draw` rotates which band of
sprites shows which crawler, so the two swap places in the sprite table on every
frame.

The same `lifecycle.rcs` source builds for Game Boy, NES and Master System
(`lifecycle.gb`, `lifecycle.nes`, `lifecycle.sms`); Master System reads the
shared crawler art from its `.nes.png` variant (ADR 0010).
