package us.pispeedlab.pilink

enum class Profile(val sampleRateHz: Int?, internal val legacy: Boolean = false) {
    V3_UNKNOWN(null), V3_15625(15625), V3_20000(20000), LEGACY_U16(null, true)
}

class Frame internal constructor(
    val sequence: Long,
    val encoding: String,
    val samples: IntArray,
    val bytes: ByteArray,
    val sampleRateHz: Int?,
    val receivedElapsedUs: Long,
    val discontinuous: Boolean
)

/** One instance per connection. Feed ordered notifications from a single thread. */
class FrameDecoder(private val profile: Profile = Profile.V3_UNKNOWN) {
    private val marker = if (profile.legacy) {
        byteArrayOf(0x80.toByte()) + ByteArray(9) { (0xf0 + it).toByte() }
    } else {
        byteArrayOf(0xa5.toByte(), 0x5a, 0xc3.toByte(), 0x3c)
    }
    private val buffer = ByteArray(if (profile.legacy) 4110 else 3119)
    private var count = 0
    private var lastUs = -1L
    private var previous: Long? = null
    private var lost = false

    fun feed(chunk: ByteArray, elapsedUs: Long): List<Frame> {
        require(elapsedUs >= 0 && elapsedUs >= lastUs)
        if (chunk.isEmpty()) return emptyList()
        if (count > 0 && elapsedUs - lastUs > 500_000) {
            count = 0
            lost = true
        }
        lastUs = elapsedUs
        val frames = mutableListOf<Frame>()
        var offset = 0
        while (offset < chunk.size) {
            val size = minOf(buffer.size - count, chunk.size - offset)
            chunk.copyInto(buffer, count, offset, offset + size)
            offset += size
            count += size
            drain(frames)
        }
        return frames
    }

    private fun drain(frames: MutableList<Frame>) {
        var i = 0
        while (i < count) {
            var prefix = 0
            while (prefix < marker.size && i + prefix < count &&
                buffer[i + prefix] == marker[prefix]) prefix++
            if (i + prefix == count) break
            if (prefix != marker.size) {
                lost = true
                i++
                continue
            }
            if (count - i < 13) break
            val size = if (profile.legacy) buffer.size else frameSize(i)
            if (count - i < size) break
            val samples = when {
                profile.legacy -> IntArray(2048) { word(i + 14 + 2 * it) }
                size == 0 || !validCrc(i, size) -> null
                else -> unpack(i + 13, i + size - 2, byte(i + 5) == 2)
            }
            if (samples == null) {
                lost = true
                i++
                continue
            }
            val seq = if (profile.legacy) word(i + 10) + (word(i + 12).toLong() shl 16)
                      else word(i + 7).toLong()
            val mask = if (profile.legacy) 0xffffffffL else 0xffffL
            if (previous != seq) {
                val gap = previous?.let { ((it + 1) and mask) != seq } ?: false
                val encoding = when {
                    profile.legacy -> "U16"
                    byte(i + 5) == 2 -> "RAW12"
                    else -> "Delta64"
                }
                frames.add(Frame(seq, encoding, samples, buffer.copyOfRange(i, i + size),
                    profile.sampleRateHz, lastUs, lost || gap))
                previous = seq
                lost = false
            }
            i += size
        }
        if (i > 0) {
            buffer.copyInto(buffer, 0, i, count)
            count -= i
        }
    }

    private fun byte(i: Int) = buffer[i].toInt() and 255
    private fun word(i: Int) = byte(i) or (byte(i + 1) shl 8)

    private fun frameSize(i: Int): Int {
        if (byte(i + 4) != 3 || word(i + 9) != 2048) return 0
        val n = word(i + 11)
        val block = byte(i + 6)
        return when {
            byte(i + 5) == 2 && block == 0 && n == 3072 -> 15 + n
            byte(i + 5) == 3 && block == 64 && n in 1120..3104 -> 15 + n
            else -> 0
        }
    }

    private fun validCrc(i: Int, size: Int): Boolean {
        var crc = 0xffff
        for (p in i + 4 until i + size - 2) {
            crc = crc xor (byte(p) shl 8)
            repeat(8) {
                crc = (crc shl 1) xor (if (crc and 0x8000 == 0) 0 else 0x1021)
            }
        }
        return (crc and 0xffff) == word(i + size - 2)
    }

    private fun unpack(start: Int, end: Int, raw: Boolean): IntArray? {
        var p = start
        val out = IntArray(2048)
        var k = 0
        repeat(32) {
            if (p >= end) return null
            val mode = if (raw) 0 else byte(p++)
            var value = 0
            if (mode != 0) {
                if (mode !in 4..12 || mode % 2 != 0 || p + 2 > end) return null
                value = word(p).toShort().toInt()
                if (value !in -2048..2047) return null
                p += 2
                out[k++] = value
            }
            val width = if (mode == 0) 12 else mode
            var bits = 0
            var available = 0
            repeat(if (mode == 0) 64 else 63) {
                while (available < width) {
                    if (p == end) return null
                    bits = bits or (byte(p++) shl available)
                    available += 8
                }
                val signed = (bits shl (32 - width)) shr (32 - width)
                bits = bits ushr width
                available -= width
                value = if (mode == 0) signed else value + signed
                if (value !in -2048..2047) return null
                out[k++] = value
            }
        }
        return if (p == end) out else null
    }
}
