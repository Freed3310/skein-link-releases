package com.skeinlink.features.control

import android.content.Context
import android.hardware.Sensor
import android.hardware.SensorEvent
import android.hardware.SensorEventListener
import android.hardware.SensorManager
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner

internal class MotionPointerSensor(
    context: Context,
) {
    private val manager = context.getSystemService(SensorManager::class.java)
    private val sensor =
        manager?.getDefaultSensor(Sensor.TYPE_GAME_ROTATION_VECTOR)
            ?: manager?.getDefaultSensor(Sensor.TYPE_ROTATION_VECTOR)
    val available: Boolean get() = sensor != null
    var sensitivity = 1.0
    private val tracker = MotionPointerTracker()
    private var listener: SensorEventListener? = null

    fun start(
        screenRotation: () -> Int,
        onDelta: (PointerDelta) -> Unit,
    ): Boolean {
        stop()
        val target = sensor ?: return false
        val quaternion = FloatArray(4)
        val observer =
            object : SensorEventListener {
                override fun onSensorChanged(event: SensorEvent) {
                    if (listener !== this) return
                    SensorManager.getQuaternionFromVector(quaternion, event.values)
                    if (quaternion.any { !it.isFinite() }) return
                    val orientation =
                        PointerQuaternion(
                            quaternion[0].toDouble(),
                            quaternion[1].toDouble(),
                            quaternion[2].toDouble(),
                            quaternion[3].toDouble(),
                        )
                    tracker.update(orientation, event.timestamp, screenRotation(), sensitivity)?.let(onDelta)
                }

                override fun onAccuracyChanged(
                    sensor: Sensor?,
                    accuracy: Int,
                ) = Unit
            }
        listener = observer
        val registered = manager?.registerListener(observer, target, 10_000) == true
        if (!registered) stop()
        return registered
    }

    fun stop() {
        listener?.let { manager?.unregisterListener(it) }
        listener = null
        tracker.reset()
    }
}

@Composable
internal fun rememberMotionPointerSensor(
    requested: Boolean,
    enabled: Boolean,
    onStop: () -> Unit,
    onCommand: (MacRemoteCommand) -> Unit,
): MotionPointerSensor {
    val context = LocalContext.current
    val sensor = remember(context) { MotionPointerSensor(context) }
    val active = requested && enabled && sensor.available
    LaunchedEffect(enabled) { if (!enabled) onStop() }
    val owner = LocalLifecycleOwner.current
    val view = LocalView.current
    val stop = rememberUpdatedState(onStop)
    val command = rememberUpdatedState(onCommand)
    DisposableEffect(sensor, active, owner, view) {
        val previousKeepScreenOn = view.keepScreenOn
        if (active) view.keepScreenOn = true
        val observer =
            LifecycleEventObserver { _, event ->
                if (event == Lifecycle.Event.ON_PAUSE || event == Lifecycle.Event.ON_STOP) {
                    sensor.stop()
                    stop.value()
                }
            }
        owner.lifecycle.addObserver(observer)
        if (active && owner.lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) {
            val started =
                sensor.start({ view.display?.rotation ?: 0 }) {
                    command.value(MacRemoteCommand("mac_pointer_move", deltaX = it.x, deltaY = it.y))
                }
            if (!started) stop.value()
        }
        onDispose {
            if (active) view.keepScreenOn = previousKeepScreenOn
            owner.lifecycle.removeObserver(observer)
            sensor.stop()
        }
    }
    return sensor
}
