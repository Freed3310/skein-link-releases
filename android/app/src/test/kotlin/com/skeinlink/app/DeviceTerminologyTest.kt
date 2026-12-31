package com.skeinlink.app

import android.app.Application
import android.content.Context
import android.content.res.Configuration
import androidx.test.core.app.ApplicationProvider
import org.junit.Assert.assertFalse
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.util.Locale

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = Application::class)
class DeviceTerminologyTest {
    @Test
    fun `device references use Android in both languages`() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val oldNames = Regex("\\bphone\\b|телефон[а-яё]*|андроид[а-яё]*", RegexOption.IGNORE_CASE)
        val resources =
            listOf(
                R.string::class.java,
                com.skeinlink.features.clipboard.R.string::class.java,
                com.skeinlink.features.control.R.string::class.java,
                com.skeinlink.features.files.R.string::class.java,
                com.skeinlink.features.media.R.string::class.java,
                com.skeinlink.features.mirror.R.string::class.java,
                com.skeinlink.features.notifications.R.string::class.java,
                com.skeinlink.features.pairing.R.string::class.java,
            )
        for (language in listOf("en", "ru")) {
            val configuration = Configuration(context.resources.configuration)
            configuration.setLocale(Locale.forLanguageTag(language))
            val localized = context.createConfigurationContext(configuration).resources
            for (resourceClass in resources) {
                for (field in resourceClass.fields) {
                    val text = localized.getString(field.getInt(null))
                    assertFalse("$language/${field.name}: $text", oldNames.containsMatchIn(text))
                }
            }
        }
    }
}
