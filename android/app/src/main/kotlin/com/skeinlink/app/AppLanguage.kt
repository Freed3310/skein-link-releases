package com.skeinlink.app

import android.content.Context
import android.content.res.Configuration
import androidx.core.content.edit
import java.util.Locale

private const val PREFS_NAME = "app_language"
private const val KEY_LANGUAGE = "language"

enum class AppLanguage(
    val tag: String?,
) {
    RUSSIAN("ru"),
    ENGLISH("en"),
    SYSTEM(null),
}

object AppLanguageStore {
    fun get(context: Context): AppLanguage {
        val stored = prefs(context).getString(KEY_LANGUAGE, null)
        return appLanguageFromStored(stored)
    }

    fun set(
        context: Context,
        language: AppLanguage,
    ) {
        prefs(context).edit { putString(KEY_LANGUAGE, language.name) }
    }

    private fun prefs(context: Context) = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
}

internal fun appLanguageFromStored(stored: String?): AppLanguage =
    AppLanguage.entries.find { it.name == stored } ?: AppLanguage.SYSTEM

fun Context.withAppLanguage(): Context {
    val tag = AppLanguageStore.get(this).tag ?: return this
    val configuration = Configuration(resources.configuration)
    configuration.setLocale(Locale.forLanguageTag(tag))
    return createConfigurationContext(configuration)
}
