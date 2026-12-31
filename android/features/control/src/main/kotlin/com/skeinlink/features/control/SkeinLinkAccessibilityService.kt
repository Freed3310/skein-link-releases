package com.skeinlink.features.control

import android.accessibilityservice.AccessibilityService
import android.content.Intent
import android.util.Log
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityWindowInfo
import com.skeinlink.features.clipboard.ClipboardCoordinator

private const val TAG = "SkeinLinkAccessibility"

class SkeinLinkAccessibilityService : AccessibilityService() {
    private var universalControlSession: AndroidUniversalControlSession? = null
    private var lastClipboardWindowId: Int? = null

    override fun onServiceConnected() {
        super.onServiceConnected()
        RemoteControlDispatcher.attach(this)
    }

    override fun onAccessibilityEvent(event: AccessibilityEvent?) {
        if (event == null || !isCopySignal(event)) return
        when {
            ClipboardCoordinator.getInstance(applicationContext).isRecentRemoteWrite() ->
                Log.i(TAG, "ignoring confirmation for the clipboard received from Mac")
            !ClipboardReaderLaunchGate.tryAcquire() ->
                Log.i(TAG, "ignoring duplicate clipboard reader launch")
            else -> {
                Log.i(TAG, "copy confirmation detected, launching reader")
                startActivity(
                    Intent(this, ClipboardReaderActivity::class.java)
                        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                )
            }
        }
    }

    override fun onInterrupt() = Unit

    override fun onUnbind(intent: Intent?): Boolean {
        endUniversalControl()
        RemoteControlDispatcher.detach(this)
        return super.onUnbind(intent)
    }

    override fun onDestroy() {
        endUniversalControl()
        RemoteControlDispatcher.detach(this)
        super.onDestroy()
    }

    internal fun dispatchUniversalControl(
        command: com.skeinlink.core.protocol.Message.RemoteControl,
    ): RemoteControlDispatchResult =
        (universalControlSession ?: AndroidUniversalControlSession(this).also { universalControlSession = it })
            .dispatch(command)

    internal fun endUniversalControl() {
        universalControlSession?.end()
        universalControlSession = null
    }

    private fun isCopySignal(event: AccessibilityEvent): Boolean {
        if (ClipboardCopySignal.isCopyConfirmation(event.eventType, event.text)) return true
        val window =
            if (ClipboardCopySignal.isOverlayWindowEvent(event.eventType, event.windowChanges, event.packageName)) {
                windows.firstOrNull { it.id == event.windowId }
            } else {
                null
            }
        val detected =
            window != null &&
                isClipboardWindow(window, event.packageName) &&
                ClipboardCopySignal.isFreshOverlaySignal(
                    event.eventType,
                    event.windowId,
                    lastClipboardWindowId,
                    event.contentChangeTypes,
                    event.source?.viewIdResourceName,
                )
        if (detected) lastClipboardWindowId = event.windowId
        return detected
    }

    private fun isClipboardWindow(
        window: AccessibilityWindowInfo,
        eventPackage: CharSequence?,
    ): Boolean {
        if (window.type != AccessibilityWindowInfo.TYPE_SYSTEM) return false
        val root = window.root
        val packageName = eventPackage ?: root?.packageName
        val hasClipboardUi =
            ClipboardCopySignal.isSystemUi(packageName) &&
                root?.findAccessibilityNodeInfosByViewId("$packageName:id/clipboard_ui")?.isNotEmpty() == true
        return ClipboardCopySignal.isClipboardOverlay(packageName, window.title, true, hasClipboardUi)
    }
}

internal object ClipboardCopySignal {
    private val phrases = listOf("copied to clipboard", "copied", "скопирован")
    private const val OVERLAY_WINDOW_CHANGES =
        AccessibilityEvent.WINDOWS_CHANGE_ADDED or AccessibilityEvent.WINDOWS_CHANGE_TITLE

    fun isOverlayWindowEvent(
        eventType: Int,
        windowChanges: Int,
        packageName: CharSequence?,
    ): Boolean =
        when (eventType) {
            AccessibilityEvent.TYPE_WINDOWS_CHANGED ->
                windowChanges and OVERLAY_WINDOW_CHANGES != 0
            AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED,
            AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED,
            -> isSystemUi(packageName)
            else -> false
        }

    fun isCopyConfirmation(
        eventType: Int,
        text: List<CharSequence>,
    ): Boolean =
        (
            eventType == AccessibilityEvent.TYPE_NOTIFICATION_STATE_CHANGED ||
                eventType == AccessibilityEvent.TYPE_ANNOUNCEMENT
        ) &&
            text.any { chunk -> phrases.any { chunk.contains(it, ignoreCase = true) } }

    fun isFreshOverlaySignal(
        eventType: Int,
        windowId: Int,
        previousWindowId: Int?,
        contentChanges: Int,
        sourceViewId: String? = null,
    ): Boolean =
        windowId != previousWindowId ||
            (
                eventType == AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED &&
                    (
                        contentChanges and AccessibilityEvent.CONTENT_CHANGE_TYPE_TEXT != 0 ||
                            (
                                contentChanges and AccessibilityEvent.CONTENT_CHANGE_TYPE_CONTENT_DESCRIPTION != 0 &&
                                    isSystemUi(sourceViewId?.substringBefore(":id/")) &&
                                    sourceViewId?.substringAfter(":id/") == "clipboard_announcement_live_region"
                            )
                    )
            )

    fun isClipboardOverlay(
        packageName: CharSequence?,
        title: CharSequence?,
        isSystemWindow: Boolean,
        hasClipboardUi: Boolean = false,
    ): Boolean = isSystemWindow && isSystemUi(packageName) && (title == "ClipboardOverlay" || hasClipboardUi)

    fun isSystemUi(packageName: CharSequence?): Boolean =
        packageName == "com.android.systemui" || packageName == "com.google.android.systemui"
}
