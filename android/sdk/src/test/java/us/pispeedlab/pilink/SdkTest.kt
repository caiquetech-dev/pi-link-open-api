package us.pispeedlab.pilink

import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.*
import org.junit.Assert.*
import org.junit.Test

class SdkTest {
    private val fixtures = File("../../fixtures")
    private val bytes get() = File(fixtures, "v3.bin").readBytes()

    @Test fun fragmentsAndAllWidths() {
        val decoder = FrameDecoder(Profile.V3_15625)
        val frames = bytes.toList().chunked(19).flatMapIndexed { i, b ->
            decoder.feed(b.toByteArray(), i * 1000L)
        }
        assertEquals(listOf(65535L, 0L, 1L, 2L), frames.map { it.sequence })
        assertTrue(frames.all { !it.discontinuous && it.sampleRateHz == 15625 })
        assertEquals(bytes.toList(), frames.flatMap { it.bytes.toList() })
        assertArrayEquals(IntArray(2048) { if (it % 2 == 0) -2048 else 2047 }, frames[0].samples)
        assertArrayEquals(frames[0].samples, frames[2].samples)
        assertArrayEquals(IntArray(2048) {
            when (it % 64) { 1 -> 0; 2 -> 2; else -> -1 }
        }, frames[1].samples)
        assertArrayEquals(IntArray(2048) { -(it % 2) }, frames[3].samples)
    }

    @Test fun damageTimeoutAndRepeat() {
        val decoder = FrameDecoder()
        val first = bytes.copyOfRange(0, 3087)
        decoder.feed(first.copyOfRange(0, 150), 0)
        val damaged = bytes.apply { this[first.size + 40] = 1 }
        val frames = decoder.feed(first + damaged, 500001)
        assertEquals(listOf(65535L, 1L, 2L), frames.map { it.sequence })
        assertEquals(listOf(true, true, false), frames.map { it.discontinuous })
        assertNull(frames[0].sampleRateHz)
    }

    @Test fun calibratedAmplitudeAndDc() {
        val bins = spectrum(IntArray(2048) { (1100 * sin(2 * PI * 64 * it / 2048)).roundToInt() + 101 })
        assertEquals(1025, bins.size)
        assertEquals(64, bins.indices.maxBy { bins[it] })
        assertEquals(1100.0, bins[64], 0.25)
        assertEquals(0.0, bins[0], 0.01)
    }

    @Test fun pitchCursorTimeAndUnit() {
        val data = File(fixtures, "pitches.json").readText()
        val session = "c9acbacec3ba48dabed47c1cf9fdf28a"
        fun parse(text: String) = PitchClient.parseBatch(text, session, 11)
        val pair = parse(data).pitches
        assertEquals(2, pair.size)
        assertEquals(pair[0].speed, pair[1].speed, 0.0)
        assertNull(pair[1].estimatedPeakAt)
        for (bad in listOf(data.replace("kmh", "mph"), data.replace("\"next_after\": 13", "\"next_after\": 14"),
            data.replace("07.210Z", "07.999Z"), data.replace("\"pitch_number\": 13", "\"pitch_number\": 12"))) {
            assertThrows(IllegalArgumentException::class.java) { parse(bad) }
        }
    }
}
