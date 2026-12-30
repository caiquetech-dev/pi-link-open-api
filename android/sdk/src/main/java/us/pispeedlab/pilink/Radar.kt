package us.pispeedlab.pilink

import android.annotation.SuppressLint
import android.bluetooth.*
import android.bluetooth.le.ScanCallback
import android.bluetooth.le.ScanResult
import android.content.Context
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import java.io.Closeable
import java.util.UUID

private val serviceId = UUID.fromString("0783b03e-8535-b5a0-7140-a304d2495cb7")
private val dataId = UUID.fromString("0783b03e-8535-b5a0-7140-a304d2495cb8")
private val cccd = UUID.fromString("00002902-0000-1000-8000-00805f9b34fb")

data class Radar(val device: BluetoothDevice, val name: String, val rssi: Int)

/** Request scan/connect permissions before calling. Close the scan before connecting. */
@SuppressLint("MissingPermission")
fun scanRadars(context: Context, found: (Radar) -> Unit, failed: (String) -> Unit): Closeable {
    val scanner = context.getSystemService(BluetoothManager::class.java)?.adapter?.bluetoothLeScanner
        ?: error("Turn on Bluetooth and try again.")
    val callback = object : ScanCallback(), Closeable {
        @Volatile private var closed = false

        override fun onScanResult(callbackType: Int, result: ScanResult) {
            if (closed) return
            val ad = result.scanRecord
            val name = ad?.deviceName ?: result.device.name.orEmpty()
            if (name.contains("CELLAB", true) || ad?.serviceUuids?.any { it.uuid == serviceId } == true) {
                found(Radar(result.device, name.ifBlank { "Radar" }, result.rssi))
            }
        }

        override fun onScanFailed(errorCode: Int) {
            if (!closed) failed("Bluetooth scan failed ($errorCode).")
        }

        override fun close() {
            if (closed) return
            closed = true
            runCatching { scanner.stopScan(this) }
        }
    }
    scanner.startScan(callback)
    return callback
}

/** Consumer callbacks are serialized on the main looper. Close to stop notifications. */
@SuppressLint("MissingPermission")
fun readFrames(
    context: Context, device: BluetoothDevice, profile: Profile,
    onFrame: (Frame) -> Unit, failed: (String) -> Unit
): Closeable = Stream(profile, onFrame, failed).apply { start(context.applicationContext, device) }

@SuppressLint("MissingPermission")
private class Stream(
    profile: Profile,
    private val onFrame: (Frame) -> Unit,
    private val failed: (String) -> Unit
) : BluetoothGattCallback(), Closeable {
    private val decoder = FrameDecoder(profile)
    private val handler = Handler(Looper.getMainLooper())
    private val origin = SystemClock.elapsedRealtimeNanos()
    private var active: BluetoothGatt? = null
    private var notify: BluetoothGattCharacteristic? = null
    private val timeout = Runnable { fail("No valid radar frame. Check the profile and connection.") }

    @Synchronized fun start(context: Context, device: BluetoothDevice) {
        active = checkNotNull(device.connectGatt(context, false, this, BluetoothDevice.TRANSPORT_LE))
        handler.postDelayed(timeout, 15_000)
    }

    private fun handle(gatt: BluetoothGatt, block: () -> Unit) {
        handler.post {
            synchronized(this) {
                if (active !== gatt) return@post
                try {
                    block()
                } catch (_: SecurityException) {
                    fail("Nearby devices permission lost.")
                } catch (_: IllegalStateException) {
                    fail("Bluetooth is unavailable.")
                }
            }
        }
    }

    override fun onConnectionStateChange(gatt: BluetoothGatt, status: Int, state: Int) =
        handle(gatt) {
            if (status != BluetoothGatt.GATT_SUCCESS || state == BluetoothProfile.STATE_DISCONNECTED) {
                fail("Radar disconnected ($status).")
            } else if (state == BluetoothProfile.STATE_CONNECTED) {
                // Negotiate the notification size before queueing the next GATT operation.
                if (!gatt.requestMtu(517)) discover(gatt)
            }
        }

    override fun onMtuChanged(gatt: BluetoothGatt, mtu: Int, status: Int) =
        handle(gatt) { if (notify == null) discover(gatt) }

    private var discovering = false
    private fun discover(gatt: BluetoothGatt) {
        if (discovering) return
        discovering = true
        if (!gatt.discoverServices()) fail("Service discovery failed.")
    }

    @Suppress("DEPRECATION")
    override fun onServicesDiscovered(gatt: BluetoothGatt, status: Int) = handle(gatt) {
        val ch = gatt.getService(serviceId)?.getCharacteristic(dataId)
        val descriptor = ch?.getDescriptor(cccd)
        if (status != BluetoothGatt.GATT_SUCCESS || ch == null || descriptor == null ||
            ch.properties and BluetoothGattCharacteristic.PROPERTY_NOTIFY == 0 ||
            !gatt.setCharacteristicNotification(ch, true)) {
            fail("Selected device has no usable radar notifications.")
            return@handle
        }
        notify = ch
        val enable = BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE
        val queued = if (Build.VERSION.SDK_INT >= 33) {
            gatt.writeDescriptor(descriptor, enable) == BluetoothStatusCodes.SUCCESS
        } else {
            descriptor.value = enable
            gatt.writeDescriptor(descriptor)
        }
        if (!queued) fail("Unable to enable notifications.")
    }

    override fun onDescriptorWrite(gatt: BluetoothGatt, d: BluetoothGattDescriptor, status: Int) =
        handle(gatt) {
            if (d.uuid == cccd && status != BluetoothGatt.GATT_SUCCESS) {
                fail("Notification subscription failed ($status).")
            }
        }

    @Suppress("OVERRIDE_DEPRECATION", "DEPRECATION")
    override fun onCharacteristicChanged(gatt: BluetoothGatt, ch: BluetoothGattCharacteristic) {
        if (Build.VERSION.SDK_INT < 33) receive(gatt, ch, ch.value.copyOf())
    }

    override fun onCharacteristicChanged(gatt: BluetoothGatt, ch: BluetoothGattCharacteristic, value: ByteArray) =
        receive(gatt, ch, value)

    @Synchronized private fun receive(gatt: BluetoothGatt, ch: BluetoothGattCharacteristic, bytes: ByteArray) {
        if (gatt !== active || ch !== notify) return
        val us = (SystemClock.elapsedRealtimeNanos() - origin) / 1000
        for (frame in decoder.feed(bytes, us)) {
            handler.removeCallbacks(timeout)
            handler.postDelayed(timeout, 10_000)
            handle(gatt) { onFrame(frame) }
        }
    }

    @Synchronized private fun fail(message: String) {
        if (active == null) return
        close()
        failed(message)
    }

    @Synchronized override fun close() {
        val gatt = active ?: return
        active = null
        handler.removeCallbacksAndMessages(null)
        runCatching { notify?.let { gatt.setCharacteristicNotification(it, false) } }
        runCatching { gatt.disconnect() }
        runCatching { gatt.close() }
    }
}
