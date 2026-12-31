package com.skeinlink.app

import android.content.Context
import androidx.core.content.edit
import com.skeinlink.design.AppThemeChoice
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

private const val PREFS_NAME = "appearance"
private const val KEY_THEME = "theme"

object ThemeStore {
    private val mutableChoice = MutableStateFlow(AppThemeChoice.SYSTEM)
    val choice: StateFlow<AppThemeChoice> = mutableChoice.asStateFlow()

    fun load(context: Context) {
        mutableChoice.value = AppThemeChoice.fromStorage(prefs(context).getString(KEY_THEME, null))
    }

    fun set(
        context: Context,
        value: AppThemeChoice,
    ) {
        if (value == mutableChoice.value) return
        mutableChoice.value = value
        prefs(context).edit { putString(KEY_THEME, value.name) }
    }

    private fun prefs(context: Context) =
        context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
}
