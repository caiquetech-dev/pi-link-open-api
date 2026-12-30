package us.pispeedlab.scope

import android.Manifest
import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.*
import android.text.InputType
import android.view.*
import android.widget.*
import com.google.zxing.integration.android.IntentIntegrator
import java.io.Closeable
import java.util.concurrent.Executors
import javax.net.ssl.SSLException
import kotlin.math.*
import us.pispeedlab.pilink.*

@Suppress("DEPRECATION")
class ScopeActivity : Activity() {
    private val main = Handler(Looper.getMainLooper())
    private val worker = Executors.newSingleThreadExecutor()
    private var connection: Closeable? = null
    @Volatile private var epoch = 0
    private var mode = "demo"
    private var freeze = false
    private var zoom = true
    private var signal = intArrayOf()
    private var rate: Int? = null
    private var seq = 0
    private var gaps = 0
    private lateinit var body: LinearLayout
    private lateinit var status: TextView
    private lateinit var details: TextView
    private lateinit var adc: Plot
    private lateinit var fft: Plot
    private lateinit var freezeButton: Button
    private lateinit var zoomButton: Button
    private lateinit var pitchLog: TextView
    private lateinit var controls: LinearLayout
    private var dialog: AlertDialog? = null
    private var scanAction: (() -> Unit)? = null

    private fun dp(n: Int) = (n * resources.displayMetrics.density).roundToInt()
    private fun label(size: Float, color: Int = Palette.muted) = TextView(this).apply {
        textSize = size
        setTextColor(color)
        setPadding(0, dp(6), 0, dp(6))
        body.addView(this)
    }

    private fun row() = LinearLayout(this).also { body.addView(it) }
    private fun LinearLayout.action(title: String, tap: () -> Unit) = Button(context).apply {
        text = title
        isAllCaps = false
        textSize = 14f
        setPadding(dp(2), 0, dp(2), 0)
        setTextColor(Color.WHITE)
        background = GradientDrawable().apply {
            cornerRadius = dp(10).toFloat()
            setColor(Palette.grid)
        }
        setOnClickListener { tap() }
        this@action.addView(this, LinearLayout.LayoutParams(0, dp(46), 1f).apply {
            setMargins(dp(2), dp(4), dp(2), dp(4))
        })
    }

    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        val scroll = ScrollView(this).apply {
            setBackgroundColor(Palette.base)
            setOnApplyWindowInsetsListener { view, insets ->
                view.setPadding(insets.systemWindowInsetLeft, insets.systemWindowInsetTop,
                    insets.systemWindowInsetRight, insets.systemWindowInsetBottom)
                insets
            }
        }
        body = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(16), dp(14), dp(16), dp(24))
        }
        scroll.addView(body)
        setContentView(scroll)
        label(12f, Palette.mint).apply { text = "PI-LINK     /     DEVELOPER SAMPLE"; letterSpacing = 0.1f }
        label(29f, Color.WHITE).apply { text = "Signal scope"; setTypeface(null, Typeface.BOLD) }
        row().apply {
            action("Demo") { demo() }
            action("Radar") { chooseProfile() }
            action("Pitches") { pair() }
            action("Stop") { stop() }
        }
        status = label(15f, Palette.mint)
        details = label(13f)
        adc = Plot(this, false)
        fft = Plot(this, true)
        for (plot in listOf(adc, fft)) {
            body.addView(plot, LinearLayout.LayoutParams(-1, dp(202)).apply { bottomMargin = dp(10) })
        }
        controls = row()
        freezeButton = controls.action("Freeze") {
            freeze = !freeze
            freezeButton.text = if (freeze) "Resume" else "Freeze"
        }
        zoomButton = controls.action("All samples") {
            zoom = !zoom
            zoomButton.text = if (zoom) "All samples" else "First 256"
            drawSignal()
        }
        pitchLog = label(16f, Color.WHITE)
        label(13f).text = "Radar reads ADC over Bluetooth. Pitches reads confirmed speeds from a separate phone running PI Speed Live. Use one mode per radar."
        demo()
    }

    private fun stop(message: String = "Stopped  ·  choose a source") {
        epoch++
        mode = "stopped"
        main.removeCallbacksAndMessages(null)
        dialog?.dismiss()
        dialog = null
        connection?.close()
        connection = null
        status.text = message
        status.setTextColor(Palette.amber)
        details.text = ""
        pitchLog.text = ""
        pitchLog.visibility = View.GONE
        signal = intArrayOf()
        for (view in listOf(adc, fft, controls)) view.visibility = View.GONE
        freeze = false
        freezeButton.text = "Freeze"
        gaps = 0
    }

    private fun display(data: IntArray, hz: Int?, title: String, meta: String) {
        if (freeze) return
        signal = data
        rate = hz
        status.setTextColor(Palette.mint)
        status.text = title
        details.text = meta
        for (view in listOf(adc, fft, controls)) view.visibility = View.VISIBLE
        drawSignal()
    }

    private fun drawSignal() {
        if (signal.isEmpty()) return
        val n = if (zoom) 256 else signal.size
        val axis = rate?.let { number((n - 1) * 1000.0 / it) + " ms" } ?: "sample ${n - 1}"
        adc.set(DoubleArray(n) { signal[it].toDouble() }, axis, "$n samples")
        val bins = spectrum(signal)
        val k = bins.indices.maxBy { bins[it] }
        val peak = if (bins[k] == 0.0) "No peak" else "Peak " + hz(k, rate, signal.size)
        fft.set(bins, hz(bins.lastIndex, rate, signal.size), peak)
    }

    private fun demo() {
        stop()
        mode = "demo"
        seq = 0
        val tick = object : Runnable {
            override fun run() {
                if (!freeze) {
                    val phase = seq++ * 0.12
                    val counts = IntArray(2048) {
                        val t = 2 * PI * it / 2048
                        (960 * sin(64 * t + phase) + 320 * cos(240 * t - phase)).roundToInt()
                    }
                    display(counts, 15625, "DEMO   /   Synthetic ADC",
                        "15,625 Hz    ·    2,048 samples    ·    Hann FFT")
                }
                main.postDelayed(this, 130)
            }
        }
        tick.run()
    }

    private fun chooseProfile() {
        stop("Choose the firmware used by your radar")
        val options = arrayOf("v3  ·  Unknown rate (bins only)", "v3  ·  15,625 Hz",
            "v3  ·  20,000 Hz", "Legacy unsigned 16  ·  no CRC")
        dialog = AlertDialog.Builder(this).setTitle("Wire profile")
            .setItems(options) { _, index -> permissions { scan(Profile.entries[index]) } }.show()
    }

    private fun permissions(block: () -> Unit) {
        val permissions = if (Build.VERSION.SDK_INT >= 31) {
            arrayOf(Manifest.permission.BLUETOOTH_SCAN, Manifest.permission.BLUETOOTH_CONNECT)
        } else arrayOf(Manifest.permission.ACCESS_FINE_LOCATION)
        if (permissions.all { checkSelfPermission(it) == PackageManager.PERMISSION_GRANTED }) {
            block()
        } else {
            scanAction = block
            requestPermissions(permissions, 12)
        }
    }

    override fun onRequestPermissionsResult(code: Int, permissions: Array<out String>, grants: IntArray) {
        super.onRequestPermissionsResult(code, permissions, grants)
        if (code != 12) return
        if (grants.isNotEmpty() && grants.all { it == PackageManager.PERMISSION_GRANTED }) scanAction?.invoke()
        else stop("Bluetooth access was denied.")
        scanAction = null
    }

    @android.annotation.SuppressLint("MissingPermission")
    private fun scan(profile: Profile) {
        stop("Scanning for radars…")
        val current = epoch
        val devices = linkedMapOf<String, Radar>()
        val list = ArrayAdapter<String>(this, android.R.layout.simple_list_item_1)
        dialog = AlertDialog.Builder(this).setTitle("Select your radar")
            .setAdapter(list) { _, i -> connect(devices.values.elementAt(i), profile) }
            .setNegativeButton("Cancel") { _, _ -> stop() }
            .setOnCancelListener { stop() }.show()
        try {
            connection = scanRadars(this, { radar ->
                if (epoch == current && devices.put(radar.device.address, radar) == null) {
                    list.add("${radar.name}   ${radar.rssi} dBm\n${radar.device.address}")
                }
            }, { if (epoch == current) stop(it) })
            main.postDelayed({
                connection?.close()
                if (devices.isEmpty()) stop("No radar. Disconnect other apps and scan again.")
                else status.text = "Scan complete  ·  select your radar"
            }, 10_000)
        } catch (_: RuntimeException) {
            stop("Check Bluetooth and nearby device access.")
        }
    }

    private fun connect(radar: Radar, profile: Profile) {
        stop("Connecting to ${radar.name}…")
        mode = "radar"
        val current = epoch
        try {
            connection = readFrames(this, radar.device, profile, { frame ->
                if (current == epoch) {
                    if (frame.discontinuous) gaps++
                    val rateText = frame.sampleRateHz?.let { "$it Hz" } ?: "Rate unknown"
                    display(frame.samples, frame.sampleRateHz, "LIVE   /   ${frame.encoding}   ·   #${frame.sequence}",
                        "$rateText   ·   $gaps gaps   ·   Hann FFT")
                }
            }, { if (current == epoch) stop(it) })
        } catch (_: RuntimeException) {
            stop("Could not open this Bluetooth device.")
        }
    }

    private fun pair() {
        stop("Pair with PI Speed Live on your private Wi-Fi.")
        val text = EditText(this).apply {
            hint = "Paste pairing text"
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
            isSaveEnabled = false
        }
        dialog = AlertDialog.Builder(this).setTitle("Receive pitches")
            .setMessage("Start a pitch session on the other phone and tap Share on Wi-Fi.")
            .setView(text).setPositiveButton("Connect") { _, _ -> listen(text.text.toString()) }
            .setNeutralButton("Scan QR") { _, _ ->
                IntentIntegrator(this).setDesiredBarcodeFormats(IntentIntegrator.QR_CODE)
                    .setPrompt("Scan the QR on the companion phone").setBeepEnabled(false)
                    .setBarcodeImageEnabled(false).setOrientationLocked(false).initiateScan()
            }.setNegativeButton("Cancel", null).show()
    }

    override fun onActivityResult(request: Int, result: Int, data: Intent?) {
        val scan = IntentIntegrator.parseActivityResult(request, result, data)
        if (scan != null) scan.contents?.let(::listen)
        else super.onActivityResult(request, result, data)
    }

    private fun listen(pairing: String) {
        stop("Connecting to PI Speed Live…")
        val client = try { PitchClient(pairing) } catch (_: Exception) {
            stop("Check the QR, certificate and phone clock.")
            return
        }
        mode = "pitches"
        connection = client
        val current = epoch
        pitchLog.visibility = View.VISIBLE
        worker.execute {
            var cursor = 0
            var retries = 0
            while (epoch == current) {
                try {
                    val batch = client.readPitches(cursor)
                    main.post {
                        if (epoch == current) {
                            status.setTextColor(Palette.mint)
                            status.text = "PITCHES   /   " + batch.state.replace('_', ' ')
                            details.text = "${batch.nextAfter} readings   ·   latest 10   ·   UTC"
                            if (batch.pitches.isNotEmpty()) {
                                val rows = batch.pitches.takeLast(10).reversed().map {
                                    "#${it.pitchNumber}    ${number(it.mph)} mph    ${number(it.speed)} km/h\n${it.confirmedAt}"
                                }
                                pitchLog.text = (rows + pitchLog.text.split("\n\n"))
                                    .filter { it.isNotBlank() }.take(10).joinToString("\n\n")
                            }
                        }
                    }
                    cursor = batch.nextAfter
                    retries = 0
                    if (batch.state == "full") return@execute
                } catch (e: Exception) {
                    if (epoch != current) return@execute
                    if (e is SSLException || e is PitchHttpException && e.status != 429 ||
                        e !is java.io.IOException || retries >= 3) {
                        main.post { if (epoch == current) stop("Read stopped. Check sharing and pair again.") }
                        return@execute
                    }
                    try {
                        Thread.sleep(1000L shl retries++)
                    } catch (_: InterruptedException) {
                        return@execute
                    }
                }
            }
        }
    }

    override fun onStop() {
        if (mode != "stopped" || connection != null) stop()
        super.onStop()
    }

    override fun onDestroy() {
        stop()
        worker.shutdownNow()
        super.onDestroy()
    }
}
