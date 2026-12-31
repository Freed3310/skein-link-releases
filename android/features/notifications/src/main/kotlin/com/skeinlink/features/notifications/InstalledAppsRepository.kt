package com.skeinlink.features.notifications

import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build

data class InstalledApp(
    val packageName: String,
    val label: String,
    val icon: android.graphics.drawable.Drawable? = null,
)

class InstalledAppsRepository(
    context: Context,
) {
    private val appContext = context.applicationContext

    fun load(): List<InstalledApp> {
        val intent = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER)
        val matches =
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                appContext.packageManager.queryIntentActivities(
                    intent,
                    PackageManager.ResolveInfoFlags.of(0L),
                )
            } else {
                @Suppress("DEPRECATION")
                appContext.packageManager.queryIntentActivities(intent, 0)
            }

        return matches
            .asSequence()
            .mapNotNull { resolveInfo ->
                val packageName = resolveInfo.activityInfo?.packageName ?: return@mapNotNull null
                if (packageName == appContext.packageName) return@mapNotNull null
                InstalledApp(
                    packageName = packageName,
                    label = resolveInfo.loadLabel(appContext.packageManager).toString().ifBlank { packageName },
                    icon = resolveInfo.loadIcon(appContext.packageManager),
                )
            }.distinctBy(InstalledApp::packageName)
            .sortedWith(compareBy(String.CASE_INSENSITIVE_ORDER, InstalledApp::label))
            .toList()
    }
}
