package us.pispeedlab.scope

import android.content.Context
import android.graphics.*
import android.view.View
import java.util.Locale
import kotlin.math.*

internal object Palette {
    val base = Color.rgb(10, 17, 27)
    val card = Color.rgb(19, 31, 46)
    val grid = Color.rgb(45, 62, 81)
    val muted = Color.rgb(165, 187, 210)
    val mint = Color.rgb(102, 245, 196)
    val blue = Color.rgb(106, 179, 255)
    val amber = Color.rgb(255, 196, 97)
}

internal fun number(value: Double) = String.format(Locale.US, "%.1f", value)
internal fun hz(bin: Int, rate: Int?, count: Int) =
    if (rate == null) "bin $bin" else number(bin.toDouble() * rate / count) + " Hz"

internal class Plot(context: Context, private val fft: Boolean) : View(context) {
    private val dp = resources.displayMetrics.density
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val path = Path()
    private var values = doubleArrayOf()
    private var end = ""
    private var info = ""
    private val accent = if (fft) Palette.blue else Palette.mint

    fun set(data: DoubleArray, axis: String, caption: String) {
        values = data
        end = axis
        info = caption
        contentDescription = (if (fft) "FFT spectrum" else "ADC waveform") + ", $info, $end"
        invalidate()
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        val w = width / dp
        val h = height / dp
        canvas.scale(dp, dp)
        paint.style = Paint.Style.FILL
        paint.color = Palette.card
        canvas.drawRoundRect(0f, 0f, w, h, 14f, 14f, paint)
        fun label(s: String, x: Float, y: Float, color: Int, size: Float, right: Boolean = false) {
            paint.style = Paint.Style.FILL
            paint.textSize = size
            paint.color = color
            paint.textAlign = if (right) Paint.Align.RIGHT else Paint.Align.LEFT
            canvas.drawText(s, x, y, paint)
        }
        label(if (fft) "FFT  /  counts" else "ADC  /  counts", 15f, 24f, accent, 14f)
        if (values.isEmpty() || w < 145) return
        label(info, w - 15, 24f, Color.WHITE, 12f, true)
        val left = 50f
        val top = 46f
        val dx = w - left - 17f
        val dy = h - top - 32f
        val min = if (fft) 0.0 else values.min()
        val max = values.max()
        val margin = max(1.0, (max - min) * 0.08)
        val lo = if (fft) 0.0 else floor(min - margin)
        val hi = ceil(max + margin)
        fun y(v: Double) = top + dy * ((hi - v) / (hi - lo)).toFloat()
        fun x(i: Int) = left + dx * i / (values.size - 1)
        paint.color = Palette.grid
        paint.strokeWidth = 0.8f
        for (i in 0..4) {
            val vx = left + dx * i / 4
            val vy = top + dy * i / 4
            canvas.drawLine(vx, top, vx, top + dy, paint)
            canvas.drawLine(left, vy, left + dx, vy, paint)
        }
        label(hi.toInt().toString(), left - 6, top + 4, Palette.muted, 10f, true)
        label(lo.toInt().toString(), left - 6, top + dy + 3, Palette.muted, 10f, true)
        label("0", left, h - 10, Palette.muted, 11f)
        label(end, left + dx, h - 10, Palette.muted, 11f, true)
        path.reset()
        path.moveTo(left, y(values[0]))
        for (i in 1 until values.size) path.lineTo(x(i), y(values[i]))
        paint.style = Paint.Style.STROKE
        paint.strokeWidth = 1.25f
        paint.color = accent
        canvas.drawPath(path, paint)
        if (fft && max > 0) {
            paint.style = Paint.Style.FILL
            canvas.drawCircle(x(values.indexOfFirst { it == max }), y(max), 3.4f, paint)
        }
    }
}
