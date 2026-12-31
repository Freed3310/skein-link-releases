package com.skeinlink.features.control

import android.accessibilityservice.GestureDescription
import android.app.KeyguardManager
import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
import android.graphics.PixelFormat
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.view.Gravity
import android.view.View
import android.view.WindowManager
import android.view.accessibility.AccessibilityNodeInfo
import com.skeinlink.core.protocol.Message

private const val SESSION_TIMEOUT_MS = 6_000L
private const val COORDINATE_MAX = 10_000
private const val TAP_DURATION_MS = 16L

internal data class UniversalPointerState(
    val active: Boolean = false,
    val x: Int = 0,
    val y: Int = 0,
) {
    fun enter(
        x: Int,
        y: Int,
    ) = UniversalPointerState(true, clampUniversalCoordinate(x), clampUniversalCoordinate(y))

    fun move(
        x: Int,
        y: Int,
    ): UniversalPointerState =
        if (active) copy(x = clampUniversalCoordinate(x), y = clampUniversalCoordinate(y)) else this

    fun exit() = UniversalPointerState()
}

internal fun clampUniversalCoordinate(value: Int): Int = value.coerceIn(0, COORDINATE_MAX)

private fun checkUniversalAvailabilityError(service: SkeinLinkAccessibilityService): String? {
    val power = service.getSystemService(PowerManager::class.java)
    val keyguard = service.getSystemService(KeyguardManager::class.java)
    return when {
        !power.isInteractive -> "android_screen_off"
        keyguard.isDeviceLocked -> "android_locked"
        else -> null
    }
}

internal class AndroidUniversalControlSession(
    private val service: SkeinLinkAccessibilityService,
) {
    private val handler = Handler(Looper.getMainLooper())
    private val windowManager = service.getSystemService(WindowManager::class.java)
    private val lowLatencyWifiLock = SessionLowLatencyWifiLock(service.applicationContext)
    private var cursorView: UniversalCursorOverlay? = null
    private var pointer = UniversalPointerState()
    private val timeout = Runnable { end() }

    fun dispatch(command: Message.RemoteControl): RemoteControlDispatchResult =
        when (command.action) {
            "uc_enter" -> enter(command.startX, command.startY)
            "uc_exit" -> {
                end()
                RemoteControlDispatchResult(true)
            }
            else -> dispatchActive(command)
        }

    private fun dispatchActive(command: Message.RemoteControl): RemoteControlDispatchResult {
        if (!pointer.active) return RemoteControlDispatchResult(false, "universal_control_inactive")
        if (command.action != "uc_move") refreshTimeout()
        return dispatchPointerCommand(command) ?: dispatchTextCommand(command)
    }

    private fun dispatchPointerCommand(command: Message.RemoteControl): RemoteControlDispatchResult? =
        when (command.action) {
            "uc_heartbeat" -> {
                val availabilityError = checkUniversalAvailabilityError(service)
                if (availabilityError != null) {
                    end()
                    RemoteControlDispatchResult(false, availabilityError)
                } else {
                    RemoteControlDispatchResult(true)
                }
            }
            "uc_move" -> {
                pointer = pointer.move(command.startX, command.startY)
                cursorView?.moveTo(pointer.x, pointer.y)
                RemoteControlDispatchResult(true)
            }
            "uc_tap" -> dispatchGesture(pointer.x, pointer.y, pointer.x, pointer.y, TAP_DURATION_MS)
            "uc_long_press" -> dispatchGesture(pointer.x, pointer.y, pointer.x, pointer.y, 650L)
            "uc_swipe" ->
                dispatchGesture(
                    command.startX,
                    command.startY,
                    command.endX,
                    command.endY,
                    command.durationMs.coerceIn(80, 2_000).toLong(),
                )
            "uc_scroll" ->
                dispatchGesture(
                    pointer.x,
                    pointer.y,
                    pointer.x + command.endX,
                    pointer.y + command.endY,
                    120L,
                )
            else -> null
        }

    private fun dispatchTextCommand(command: Message.RemoteControl): RemoteControlDispatchResult =
        when (command.action) {
            "uc_text" -> service.dispatchRemoteText(command.copy(action = "text"))
            "uc_delete_backward" -> service.dispatchRemoteText(command.copy(action = "delete_backward"))
            "uc_delete_forward" -> service.dispatchRemoteText(command.copy(action = "delete_forward"))
            "uc_select_all" -> service.dispatchRemoteSelectAll()
            "uc_copy" -> service.dispatchRemoteFocusedNodeAction(AccessibilityNodeInfo.ACTION_COPY)
            "uc_cut" -> service.dispatchRemoteFocusedNodeAction(AccessibilityNodeInfo.ACTION_CUT)
            "uc_paste" -> service.dispatchRemoteFocusedNodeAction(AccessibilityNodeInfo.ACTION_PASTE)
            "uc_enter_key" -> service.dispatchRemoteImeEnter()
            "uc_back" ->
                service.dispatchRemoteGlobalAction(
                    android.accessibilityservice.AccessibilityService.GLOBAL_ACTION_BACK,
                )
            else -> RemoteControlDispatchResult(false, "unsupported_action")
        }

    fun end() {
        handler.removeCallbacks(timeout)
        pointer = pointer.exit()
        lowLatencyWifiLock.release()
        cursorView?.let { view -> runCatching { windowManager.removeViewImmediate(view) } }
        cursorView = null
    }

    private fun enter(
        x: Int,
        y: Int,
    ): RemoteControlDispatchResult {
        val availabilityError = checkUniversalAvailabilityError(service)
        return when {
            availabilityError != null -> RemoteControlDispatchResult(false, availabilityError)
            !ensureCursorOverlay() -> RemoteControlDispatchResult(false, "cursor_overlay_unavailable")
            else -> activatePointer(x, y)
        }
    }

    private fun activatePointer(
        x: Int,
        y: Int,
    ): RemoteControlDispatchResult {
        pointer = pointer.enter(x, y)
        lowLatencyWifiLock.acquire()
        cursorView?.moveTo(pointer.x, pointer.y)
        refreshTimeout()
        return RemoteControlDispatchResult(true)
    }

    private fun ensureCursorOverlay(): Boolean {
        if (cursorView != null) return true
        val overlay = UniversalCursorOverlay(service)
        val params =
            WindowManager
                .LayoutParams(
                    WindowManager.LayoutParams.MATCH_PARENT,
                    WindowManager.LayoutParams.MATCH_PARENT,
                    WindowManager.LayoutParams.TYPE_ACCESSIBILITY_OVERLAY,
                    WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or
                        WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE or
                        WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN or
                        WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
                    PixelFormat.TRANSLUCENT,
                ).apply {
                    gravity = Gravity.TOP or Gravity.START
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                        layoutInDisplayCutoutMode =
                            WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
                    }
                }
        return runCatching { windowManager.addView(overlay, params) }
            .onSuccess { cursorView = overlay }
            .isSuccess
    }

    private fun refreshTimeout() {
        handler.removeCallbacks(timeout)
        handler.postDelayed(timeout, SESSION_TIMEOUT_MS)
    }

    private fun dispatchGesture(
        startX: Int,
        startY: Int,
        endX: Int,
        endY: Int,
        durationMs: Long,
    ): RemoteControlDispatchResult {
        val (width, height) = screenBoundsPx(windowManager, service)
        val path =
            Path().apply {
                moveTo(
                    normalizedRemoteCoordinate(startX, width),
                    normalizedRemoteCoordinate(startY, height),
                )
                lineTo(
                    normalizedRemoteCoordinate(endX, width),
                    normalizedRemoteCoordinate(endY, height),
                )
            }
        val gesture =
            GestureDescription
                .Builder()
                .addStroke(GestureDescription.StrokeDescription(path, 0, durationMs))
                .build()
        return if (service.dispatchGesture(gesture, null, null)) {
            RemoteControlDispatchResult(true)
        } else {
            RemoteControlDispatchResult(false, "gesture_rejected")
        }
    }
}

private fun screenBoundsPx(
    windowManager: WindowManager,
    service: SkeinLinkAccessibilityService,
): Pair<Int, Int> =
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
        val bounds = windowManager.currentWindowMetrics.bounds
        bounds.width() to bounds.height()
    } else {
        val metrics = service.resources.displayMetrics
        metrics.widthPixels to metrics.heightPixels
    }

private class SessionLowLatencyWifiLock(
    context: Context,
) {
    private val wifiManager = context.getSystemService(WifiManager::class.java)
    private var lock: WifiManager.WifiLock? = null

    fun acquire() {
        runCatching {
            val active =
                lock
                    ?: wifiManager
                        ?.createWifiLock(WifiManager.WIFI_MODE_FULL_LOW_LATENCY, "skeinlink:universal_control")
                        ?.apply { setReferenceCounted(false) }
                        .also { lock = it }
            if (active != null && !active.isHeld) active.acquire()
        }
    }

    fun release() {
        runCatching { lock?.let { if (it.isHeld) it.release() } }
        lock = null
    }
}

private class UniversalCursorOverlay(
    context: Context,
) : View(context) {
    private val fill =
        Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = Color.rgb(30, 30, 34)
            style = Paint.Style.FILL
        }
    private val outline =
        Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = Color.WHITE
            style = Paint.Style.STROKE
            strokeWidth = 3f * resources.displayMetrics.density
            strokeJoin = Paint.Join.ROUND
        }
    private val cursor =
        Path().apply {
            moveTo(0f, 0f)
            lineTo(0f, 25f)
            lineTo(7f, 19f)
            lineTo(12f, 31f)
            lineTo(18f, 28f)
            lineTo(13f, 17f)
            lineTo(23f, 17f)
            close()
        }
    private var normalizedX = 0
    private var normalizedY = 0

    fun moveTo(
        x: Int,
        y: Int,
    ) {
        normalizedX = clampUniversalCoordinate(x)
        normalizedY = clampUniversalCoordinate(y)
        postInvalidateOnAnimation()
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        val scale = resources.displayMetrics.density * 0.82f
        val x = normalizedRemoteCoordinate(normalizedX, width)
        val y = normalizedRemoteCoordinate(normalizedY, height)
        canvas.save()
        canvas.translate(x, y)
        canvas.scale(scale, scale)
        canvas.drawPath(cursor, outline)
        canvas.drawPath(cursor, fill)
        canvas.restore()
    }
}
