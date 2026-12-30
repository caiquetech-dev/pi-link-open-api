package us.pispeedlab.pilink

import org.json.JSONObject
import java.io.Closeable
import java.io.IOException
import java.net.Proxy
import java.net.URL
import java.security.KeyStore
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import java.time.Instant
import java.util.Base64
import javax.net.ssl.*

data class Pitch(
    val pitchNumber: Int,
    val speed: Double,
    val unit: String,
    val confirmedAt: Instant,
    val estimatedPeakAt: Instant?
) {
    val mph get() = speed / 1.609344
}

data class PitchBatch(
    val sessionId: String, val state: String, val serverTime: Instant,
    val pitches: List<Pitch>, val nextAfter: Int
)

class PitchHttpException(val status: Int) : IOException("Pitch API returned $status.")

/** Use one worker thread for reads. Close from any thread to cancel an in-flight read. */
class PitchClient(pairing: String) : Closeable {
    val sessionId: String
    private val origin: String
    private val token: String
    private val cert: X509Certificate
    private val tls: SSLSocketFactory
    private var active: HttpsURLConnection? = null
    @Volatile private var closed = false

    init {
        require(pairing.length <= 8192)
        val obj = JSONObject(pairing)
        val host = obj.getString("host")
        val ip = host.split('.').map { it.toInt() }
        require(ip.size == 4 && ip.all { it in 0..255 } && ip.joinToString(".") == host)
        require(ip[0] == 10 || ip[0] == 172 && ip[1] in 16..31 ||
            ip[0] == 192 && ip[1] == 168 || host == "127.0.0.1")
        val port = obj.int("port")
        require(port in 1..65535)
        origin = "https://$host:$port"
        sessionId = obj.getString("session_id")
        token = obj.getString("token")
        require(sessionId.matches(Regex("[a-f0-9]{32}")) && token.matches(Regex("[A-Za-z0-9_-]{43}")))
        val bytes = Base64.getDecoder().decode(obj.getString("certificate"))
        cert = CertificateFactory.getInstance("X.509")
            .generateCertificate(bytes.inputStream()) as X509Certificate
        cert.checkValidity()
        require(cert.subjectAlternativeNames?.any { it[0] == 7 && it[1] == host } == true)
        val store = KeyStore.getInstance(KeyStore.getDefaultType()).apply {
            load(null)
            setCertificateEntry("companion", cert)
        }
        val trust = TrustManagerFactory.getInstance(TrustManagerFactory.getDefaultAlgorithm())
        trust.init(store)
        tls = SSLContext.getInstance("TLS").apply { init(null, trust.trustManagers, null) }.socketFactory
    }

    fun readPitches(after: Int, waitMs: Int = 15_000): PitchBatch {
        require(after in 0..1000 && waitMs in 0..15_000)
        cert.checkValidity()
        val url = URL("$origin/v1/pitches?after=$after&wait_ms=$waitMs")
        val conn = url.openConnection(Proxy.NO_PROXY) as HttpsURLConnection
        conn.connectTimeout = 6000
        conn.readTimeout = 22000
        conn.useCaches = false
        conn.instanceFollowRedirects = false
        conn.sslSocketFactory = tls
        val defaultVerifier = HttpsURLConnection.getDefaultHostnameVerifier()
        conn.hostnameVerifier = HostnameVerifier { host, session ->
            host == url.host && session.peerCertificates.firstOrNull() == cert &&
                defaultVerifier.verify(host, session)
        }
        conn.setRequestProperty("Authorization", "Bearer $token")
        conn.setRequestProperty("Accept", "application/json")
        synchronized(this) {
            check(!closed && active == null)
            active = conn
        }
        try {
            if (conn.responseCode != 200) throw PitchHttpException(conn.responseCode)
            val body = StringBuilder()
            conn.inputStream.bufferedReader().use { input ->
                val chars = CharArray(4096)
                while (true) {
                    val n = input.read(chars)
                    if (n == -1) break
                    require(body.length + n <= 512 * 1024)
                    body.append(chars, 0, n)
                }
            }
            check(!closed)
            return parseBatch(body.toString(), sessionId, after)
        } finally {
            synchronized(this) { active = null }
            conn.disconnect()
        }
    }

    @Synchronized override fun close() {
        closed = true
        active?.disconnect()
    }

    companion object {
        private fun JSONObject.int(key: String): Int {
            val n = get(key)
            require(n is Int || n is Long)
            return Math.toIntExact((n as Number).toLong())
        }

        private val iso = Regex("""\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z""")
        private fun time(value: String): Instant {
            require(iso.matches(value))
            return Instant.parse(value)
        }

        fun parseBatch(body: String, sessionId: String, after: Int): PitchBatch {
            val root = JSONObject(body)
            val state = root.getString("state")
            val next = root.int("next_after")
            val server = time(root.getString("server_time"))
            require(root.getString("session_id") == sessionId)
            require(state in setOf("measuring", "waiting_for_radar", "full"))
            require(after in 0..1000 && next in after..1000 && (state == "full") == (next == 1000))
            val rows = root.getJSONArray("pitches")
            require(rows.length() == next - after)
            val pitches = List(rows.length()) { i ->
                val row = rows.getJSONObject(i)
                val number = row.int("pitch_number")
                require(number == after + i + 1 && row.getString("unit") == "kmh")
                val speed = (row.get("speed") as Number).toDouble()
                require(speed.isFinite() && speed > 0)
                val confirmed = time(row.getString("confirmed_at"))
                val peak = row.get("estimated_peak_at")
                val estimate = if (peak == JSONObject.NULL) null else time(peak as String)
                require(confirmed <= server && (estimate == null || estimate <= confirmed))
                Pitch(number, speed, "kmh", confirmed, estimate)
            }
            return PitchBatch(sessionId, state, server, pitches, next)
        }
    }
}
