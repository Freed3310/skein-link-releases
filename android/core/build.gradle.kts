plugins {
    alias(libs.plugins.kotlin.jvm)
    alias(libs.plugins.kotlin.serialization)
}

kotlin {
    jvmToolchain(17)
}

dependencies {
    implementation(libs.kotlinx.coroutines.core)
    implementation(libs.kotlinx.serialization.core)
    implementation(libs.kotlinx.serialization.cbor)

    testImplementation(libs.junit)
}

val testSourceSet = the<org.gradle.api.tasks.SourceSetContainer>()["test"]

tasks.register<Test>("updateGoldenFixtures") {
    group = "verification"
    description = "Regenerates checked-in protocol golden fixtures for an intentional wire change"
    testClassesDirs = testSourceSet.output.classesDirs
    classpath = testSourceSet.runtimeClasspath
    filter.includeTestsMatching("com.skeinlink.core.golden.GoldenFixturesTest")
    systemProperty("skeinlink.updateGoldenFixtures", "true")
    outputs.upToDateWhen { false }
}
