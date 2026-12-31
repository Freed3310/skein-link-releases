import java.util.Properties

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.compose.compiler)
}

// Храним ключ и пароли отдельно от исходников.
val releaseSigning =
    Properties().apply {
        val file =
            rootProject.file(
                providers.environmentVariable("SKEINLINK_KEYSTORE_PROPERTIES").getOrElse("keystore.properties"),
            )
        if (file.exists()) file.inputStream().use(::load)
    }

val releaseVersion = providers.gradleProperty("skeinlink.version").get()
android {
    namespace = "com.skeinlink.app"
    compileSdk = 37
    testBuildType = providers.gradleProperty("skeinlink.testBuildType").orElse("debug").get()

    defaultConfig {
        applicationId = "com.skeinlink.app"
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
        minSdk = 32
        targetSdk = 35
        versionCode = 3
        versionName = releaseVersion
    }

    signingConfigs {
        if (releaseSigning.isNotEmpty()) {
            create("release") {
                storeFile = file(releaseSigning.getProperty("storeFile"))
                storePassword = releaseSigning.getProperty("storePassword")
                keyAlias = releaseSigning.getProperty("keyAlias")
                keyPassword = releaseSigning.getProperty("keyPassword")
                enableV2Signing = true
                enableV3Signing = true
            }
        }
    }

    buildTypes {
        release {
            signingConfig = signingConfigs.findByName("release")
            optimization {
                enable = true
            }
        }
        create("releaseTest") {
            initWith(getByName("release"))
            matchingFallbacks += "release"
            applicationIdSuffix = ".uitest"
            signingConfig = signingConfigs.getByName("debug")
            proguardFile("release-test-rules.pro")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    kotlin {
        compilerOptions {
            jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
        }
    }

    buildFeatures {
        compose = true
        buildConfig = true
    }

    bundle {
        language {
            enableSplit = false
        }
    }

    testOptions { unitTests.isIncludeAndroidResources = true }

    lint {
        disable += "OldTargetApi"
    }
}

dependencies {
    implementation(project(":core"))
    implementation(project(":design"))
    implementation(project(":identity"))
    implementation(project(":transport-lan"))
    implementation(project(":transport-ble"))
    implementation(project(":transport-usb"))
    implementation(project(":transport-cloud"))
    implementation(project(":features:pairing"))
    implementation(project(":features:clipboard"))
    implementation(project(":features:notifications"))
    implementation(project(":features:files"))
    implementation(project(":features:mirror"))
    implementation(project(":features:control"))
    implementation(project(":features:media"))

    implementation(libs.mlkit.document.scanner)
    implementation(libs.androidx.core.ktx)
    implementation(libs.kotlinx.serialization.core)

    implementation(platform(libs.compose.bom))
    implementation(libs.compose.backdrop)
    implementation(libs.compose.animation)
    implementation(libs.compose.foundation)
    implementation(libs.compose.ui)
    implementation(libs.compose.material3)
    implementation(libs.compose.material.icons.core)
    implementation(libs.compose.material.icons.extended)
    implementation(libs.compose.ui.tooling.preview)
    debugImplementation(libs.compose.ui.tooling)
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)

    androidTestImplementation(libs.androidx.test.runner)
    androidTestImplementation(libs.junit)

    testImplementation(libs.robolectric)
    testImplementation(libs.androidx.test.core)
    testImplementation(libs.junit)
    testImplementation(libs.kotlinx.coroutines.test)
}

abstract class PrepareLegalAssets : Sync() {
    @get:OutputDirectory abstract val outputDir: DirectoryProperty
}

androidComponents.onVariants { variant ->
    val task =
        tasks.register<PrepareLegalAssets>("prepare${variant.name.replaceFirstChar { it.uppercase() }}LegalAssets") {
            val repo = rootDir.parentFile
            into(outputDir)
            into("legal") {
                from(repo.resolve("LICENSE"), repo.resolve("NOTICE"), repo.resolve("EXCEPTION.txt"))
                from(repo.resolve("licenses/common"), repo.resolve("licenses/android"))
            }
        }
    variant.sources.assets?.addGeneratedSourceDirectory(task, PrepareLegalAssets::outputDir)
}
