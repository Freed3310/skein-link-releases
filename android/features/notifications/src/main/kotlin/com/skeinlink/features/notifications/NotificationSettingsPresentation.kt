package com.skeinlink.features.notifications

data class NotificationSettingsPresentation(
    val accessGranted: Boolean,
    val mirroringEnabled: Boolean,
    val apps: List<InstalledApp>,
    val disabledPackages: Set<String>,
    val onOpenSettings: () -> Unit,
    val onMirroringChanged: (Boolean) -> Unit,
    val onAllAppsChanged: (Boolean) -> Unit,
    val onPackageAllowed: (String, Boolean) -> Unit,
)
