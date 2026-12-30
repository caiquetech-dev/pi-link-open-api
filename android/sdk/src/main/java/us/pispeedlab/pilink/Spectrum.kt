package us.pispeedlab.pilink

import kotlin.math.*

/** One-sided peak amplitude in ADC counts. Bin k is k * sampleRateHz / N. */
fun spectrum(samples: IntArray): DoubleArray {
    val n = samples.size
    require(n >= 4 && n.countOneBits() == 1)
    val mean = samples.average()
    val real = DoubleArray(n) { (samples[it] - mean) * (0.5 - 0.5 * cos(2 * PI * it / n)) }
    val imaginary = DoubleArray(n)
    val shift = 32 - n.countTrailingZeroBits()
    for (i in 0 until n) {
        val j = Integer.reverse(i) ushr shift
        if (j > i) {
            val t = real[i]
            real[i] = real[j]
            real[j] = t
        }
    }
    var size = 2
    while (size <= n) {
        for (k in 0 until size / 2) {
            val a = -2 * PI * k / size
            val c = cos(a)
            val s = sin(a)
            for (i in k until n step size) {
                val j = i + size / 2
                val r = c * real[j] - s * imaginary[j]
                val v = c * imaginary[j] + s * real[j]
                real[j] = real[i] - r
                imaginary[j] = imaginary[i] - v
                real[i] += r
                imaginary[i] += v
            }
        }
        size *= 2
    }
    return DoubleArray(n / 2 + 1) { k ->
        val multiplier = if (k == 0 || k == n / 2) 2.0 else 4.0
        hypot(real[k], imaginary[k]) * multiplier / n
    }
}
