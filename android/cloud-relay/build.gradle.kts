plugins {
    alias(libs.plugins.kotlin.jvm)
    application
}

kotlin {
    jvmToolchain(17)
}

application {
    mainClass.set("com.skeinlink.cloudrelay.MainKt")
}

dependencies {
    testImplementation(libs.junit)
}

distributions.main {
    contents {
        val repo = rootDir.parentFile
        from(repo) { include("LICENSE", "NOTICE") }
        into("licenses") {
            from(repo.resolve("licenses/common"), repo.resolve("licenses/relay"))
        }
    }
}
