package com.skeinlink.app

import android.content.Context
import androidx.core.content.edit

private const val PREFS_NAME = "accessibility_prompt"
private const val KEY_SHOWN_FOR_CURRENT_PAIRING = "shown_for_current_pairing"

internal object AccessibilityPromptStore {
    fun hasShown(context: Context): Boolean = prefs(context).getBoolean(KEY_SHOWN_FOR_CURRENT_PAIRING, false)

    fun markShown(context: Context) {
        prefs(context).edit { putBoolean(KEY_SHOWN_FOR_CURRENT_PAIRING, true) }
    }

    fun reset(context: Context) {
        prefs(context).edit { remove(KEY_SHOWN_FOR_CURRENT_PAIRING) }
    }

    private fun prefs(context: Context) = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
}
