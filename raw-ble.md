# PI-Link RAW over Bluetooth LE

Beta wire specification for a direct connection to one radar. All examples are synthetic. Check the profile against your device before relying on the samples. To receive **pitch speeds**, use the [companion app](README.md#receive-pitch-speeds).

Connect only to a radar you own or have permission to use. A name, signal strength, UUID or valid frame CRC cannot establish device ownership. If multiple radars match, confirm the intended device before subscribing. The companion app's sharing token protects only its HTTPS API. Pairing requirements on production radars are still unverified.

## Connect

| GATT item | UUID |
| --- | --- |
| Service | `0783b03e-8535-b5a0-7140-a304d2495cb7` |
| Data characteristic, Notify | `0783b03e-8535-b5a0-7140-a304d2495cb8` |

1. Disconnect other radar clients, including the companion app. Use one BLE client per radar for this beta.
2. Scan for the advertised service or a name containing `CELLAB`. Let the user choose the device. Names are hints. Discover the service and verify the characteristic and Notify property after connecting.
3. Register the value callback and enable notifications, including the client characteristic configuration descriptor (CCCD). Check subscription success. The reference app sends no separate start command. See the [Android BLE guide](https://developer.android.com/develop/connectivity/bluetooth/ble/transfer-ble-data) and [Windows GATT guide](https://learn.microsoft.com/en-us/windows/apps/develop/devices-sensors/gatt-client).
4. Feed the bytes from each callback in arrival order. Declare the stream ready at the first valid frame. Disable notifications and release the connection on exit. Discard callbacks and partial frames from old connections.

## ADC12 v3

One frame contains 2,048 time-ordered, signed ADC counts. The header carries no sample rate, capture timestamp, speed or pitch number. A frame sequence counts frames, including periods of silence.

**Confirm the sample rate from the firmware profile.** The reference RAW12 profile uses a nominal 15,625 samples/s (131.072 ms per frame). A 20,000 samples/s firmware variant (102.4 ms per frame) can produce identical v3 RAW12 bytes. Neither the encoding nor the BLE delivery interval identifies the rate reliably. If the rate is unknown, keep the counts, set the SDK field `sampleRateHz` (C# `SampleRateHz`) to `null` and skip time and frequency calculations based on sample spacing.

All multi-byte fields are little-endian. Offsets start at zero.

| Offset | Bytes | Field | Accepted value |
| ---: | ---: | --- | --- |
| 0 | 4 | Marker | `A5 5A C3 3C` |
| 4 | 1 | Version | `03` |
| 5 | 1 | Encoding | `02` RAW12 or `03` Delta64 |
| 6 | 1 | Block size | `00` for RAW12, `40` (64) for Delta64 |
| 7 | 2 | Sequence | Unsigned, wraps from 65535 to 0 |
| 9 | 2 | Sample count | 2048 |
| 11 | 2 | Payload size N | RAW12 requires 3072. Delta64 requires 1120–3104 and 32 complete blocks |
| 13 | N | Payload | See decoding rules below |
| 13 + N | 2 | CRC | CRC-16 over bytes `[4, 13 + N)` |

Total length is `15 + N`, at most 3,119 bytes. The CRC uses polynomial `0x1021`, initial value `0xFFFF`, no reflection, no final XOR. Process the high bit of each byte first. The ASCII bytes of `123456789` give `0x29B1`, transmitted as `B1 29`. Exclude the marker and the CRC field.

### RAW12

Read signed two's-complement values, least significant bit first. For each three bytes `a b c`, unpack two samples in order.

```python
def unpack_pair(a, b, c):
    def signed12(n):
        return n - 4096 if n >= 2048 else n
    return signed12(a | ((b & 15) << 8)), signed12((b >> 4) | (c << 4))
```

### Delta64

Each of the 32 blocks starts on a byte boundary with a one-byte mode and reconstructs exactly 64 counts.

* Mode 0 carries 96 bytes of RAW12 after the mode byte.
* Modes 4, 6, 8, 10 and 12 carry a signed 16-bit first count followed by 63 signed two's-complement differences of the indicated width. Read the packed differences least significant bit first. Add each difference to the previous count without wrapping. Consume `ceil(63 × mode / 8)` bytes for the differences, ignoring final padding bits. Each block starts with its own first count.
* Reject unknown modes, truncated blocks, counts outside −2048…2047 or leftover payload bytes. The overall payload limit still applies.

## Stream assembly and loss

* A notification can contain any fraction of a frame, including the end of one and the start of the next. Search for the marker, retaining a possible split prefix. Wait for the header, bound N, then wait for the exact frame length. Never split a valid payload at an embedded marker.
* On a bad header, CRC or payload, discard the first byte of that candidate and search again, including its buffered tail. Drain all complete frames. Buffer at most one incomplete candidate between callbacks. After a gap of more than 500 ms between notifications, discard partial bytes before appending new data.
* Only valid frames advance sequence tracking. Drop an immediate repeat of the last accepted sequence. For any other unexpected sequence, flag a discontinuity and emit the new frame. Compare modulo 65536. A jump can also mean a reset. Never invent missing samples.
* Flag the next accepted frame after corruption or a partial-frame timeout as discontinuous. Start a new sequence history after reconnect. Use the host's monotonic receipt time of the final fragment for diagnostics only.

## Earlier formats

Select a matching profile explicitly for older hardware. Only Legacy unsigned 16 has an SDK decoder in this beta. The v3 decoder must never reinterpret a failed v3 CRC as another format.

| Profile | BLE layout | Integrity |
| --- | --- | --- |
| Legacy unsigned 16 | `80 F0 F1 F2 F3 F4 F5 F6 F7 F8`, unsigned 32-bit LE sequence, 2,048 unsigned 16-bit LE counts. Total 4,110 bytes. | No frame CRC. Check length, marker and sequence modulo 2³². |
| STM32 packed 12 | `A5 5A C3 3C`, unsigned 8-bit sequence, 900 bytes for 600 **unsigned** counts using the RAW12 bit layout before sign extension. | The reference BLE assembler consumes 905 bytes. Some decoder tests include a trailing byte. Hardware verification is pending. |

The STM32 marker overlaps v3. Leave this older profile out of automatic detection. Neither earlier layout supplies a sample rate in its header.

## Decoder test vectors

Build each frame as `A5 5A C3 3C` + the nine header bytes below + expanded payload + the two CRC bytes in wire order. All byte strings are hexadecimal. Repetition applies to the entire parenthesized group.

| Header after marker | Payload | CRC | Expected counts |
| --- | --- | --- | --- |
| `03 02 00 FF FF 00 08 00 0C` | `(00 F8 7F) × 1024` | `B9 4F` | −2048, 2047 repeated 1,024 times |
| `03 03 40 00 00 00 08 60 04` | `(04 FF FF 21 0D + 30 zero bytes) × 32` | `FF 79` | Each block starts −1, 0, 2, −1, then 60 more −1 values |
| `03 03 40 01 00 00 08 20 0C` | `(00 + (00 F8 7F) × 32) × 32` | `B9 CE` | Same counts as the first vector |

Feed the three frames consecutively to check the wrap at 65535. Flip one payload bit in the middle frame without updating the CRC. The decoder must now return only sequences 65535 and 1, with a discontinuity on 1.
