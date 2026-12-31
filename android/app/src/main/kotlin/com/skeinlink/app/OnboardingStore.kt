package com.skeinlink.app

import android.content.Context

private const val PREFS_NAME = "onboarding"
private const val KEY_COMPLETED_V2 = "completed_v2"

internal object OnboardingStore {
    fun isCompleted(context: Context): Boolean =
        context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE).getBoolean(KEY_COMPLETED_V2, false)

    fun markCompleted(context: Context): Boolean =
        context
            .getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
            .edit()
            .putBoolean(KEY_COMPLETED_V2, true)
            .commit()
}
