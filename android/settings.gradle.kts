pluginManagement {
    repositories {
        google()
        mavenCentral()
        gradlePluginPortal()
    }
}

dependencyResolutionManagement {
    repositoriesMode.set(RepositoriesMode.FAIL_ON_PROJECT_REPOS)
    repositories {
        google()
        mavenCentral()
    }
}

rootProject.name = "skein-link"

include(
    ":app",
    ":core",
    ":design",
    ":identity",
    ":transport-lan",
    ":transport-ble",
    ":transport-usb",
    ":transport-cloud",
    ":cloud-relay",
    ":features:pairing",
    ":features:clipboard",
    ":features:notifications",
    ":features:files",
    ":features:mirror",
    ":features:control",
    ":features:media",
)
