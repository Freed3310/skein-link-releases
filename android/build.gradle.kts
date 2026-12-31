import groovy.json.JsonOutput
import groovy.json.JsonSlurper
import java.net.URLEncoder

plugins {
    alias(libs.plugins.android.application) apply false
    alias(libs.plugins.android.library) apply false
    alias(libs.plugins.kotlin.jvm) apply false
    alias(libs.plugins.kotlin.serialization) apply false
    alias(libs.plugins.ktlint) apply false
    alias(libs.plugins.detekt) apply false
    alias(libs.plugins.ksp) apply false
    alias(libs.plugins.room) apply false
}

val releaseVersion = providers.gradleProperty("skeinlink.version")

allprojects {
    version = releaseVersion.get()
    configurations.configureEach {
        if (isCanBeResolved) resolutionStrategy.activateDependencyLocking()
    }
}

fun releaseComponents(lockFile: File, configuration: String): List<Map<String, String>> =
    lockFile
        .readLines()
        .asSequence()
        .filter { it.isNotBlank() && !it.startsWith("#") }
        .mapNotNull { line ->
            val parts = line.split('=', limit = 2)
            if (parts.size != 2 || configuration !in parts[1].split(',')) return@mapNotNull null
            val coordinates = parts[0].split(':')
            if (coordinates.size != 3) return@mapNotNull null
            val (group, name, version) = coordinates
            val encode = { value: String -> URLEncoder.encode(value, Charsets.UTF_8).replace("+", "%20") }
            val reference = "pkg:maven/${encode(group)}/${encode(name)}@${encode(version)}"
            mapOf(
                "type" to "library",
                "bom-ref" to reference,
                "group" to group,
                "name" to name,
                "version" to version,
                "purl" to reference,
            )
        }.distinctBy { it.getValue("bom-ref") }
        .sortedBy { it.getValue("bom-ref") }
        .toList()

fun writeReleaseSbom(
    output: File,
    applicationName: String,
    applicationVersion: String,
    components: List<Map<String, String>>,
) {
    val applicationRef = "pkg:generic/skeinlink/${applicationName}@${applicationVersion}"
    val bom =
        linkedMapOf(
            "bomFormat" to "CycloneDX",
            "specVersion" to "1.6",
            "version" to 1,
            "metadata" to
                mapOf(
                    "component" to
                        linkedMapOf(
                            "type" to "application",
                            "bom-ref" to applicationRef,
                            "name" to applicationName,
                            "version" to applicationVersion,
                        ),
                ),
            "components" to components,
            "dependencies" to
                listOf(
                    mapOf(
                        "ref" to applicationRef,
                        "dependsOn" to components.map { it.getValue("bom-ref") },
                    ),
                ) + components.map { mapOf("ref" to it.getValue("bom-ref"), "dependsOn" to emptyList<String>()) },
        )
    output.parentFile.mkdirs()
    output.writeText(JsonOutput.prettyPrint(JsonOutput.toJson(bom)) + "\n")
}

val releaseSbomDirectory = layout.buildDirectory.dir("reports/sbom")

tasks.register("generateReleaseSbom") {
    description = "Generates deterministic CycloneDX SBOMs from locked release dependencies."
    val androidLock = file("app/gradle.lockfile")
    val relayLock = file("cloud-relay/gradle.lockfile")
    inputs.files(androidLock, relayLock)
    outputs.dir(releaseSbomDirectory)
    doLast {
        check(androidLock.isFile && relayLock.isFile) {
            "Dependency lockfiles are missing; regenerate them with --write-locks first"
        }
        writeReleaseSbom(
            releaseSbomDirectory.get().file("skein-link-android.cdx.json").asFile,
            "skein-link-android",
            releaseVersion.get(),
            releaseComponents(androidLock, "releaseRuntimeClasspath"),
        )
        writeReleaseSbom(
            releaseSbomDirectory.get().file("skein-link-relay.cdx.json").asFile,
            "skein-link-relay",
            releaseVersion.get(),
            releaseComponents(relayLock, "runtimeClasspath"),
        )
    }
}

tasks.register("verifyReleaseSbom") {
    description = "Checks generated release SBOM identity and non-empty dependency inventories."
    dependsOn("generateReleaseSbom")
    doLast {
        listOf("skein-link-android.cdx.json", "skein-link-relay.cdx.json").forEach { name ->
            val parsed = JsonSlurper().parse(releaseSbomDirectory.get().file(name).asFile) as Map<*, *>
            check(parsed["bomFormat"] == "CycloneDX" && parsed["specVersion"] == "1.6") {
                "$name is not a CycloneDX 1.6 document"
            }
            check((parsed["components"] as? List<*>)?.isNotEmpty() == true) {
                "$name contains no locked runtime components"
            }
        }
    }
}

subprojects {
    apply(plugin = "org.jlleitschuh.gradle.ktlint")
    apply(plugin = "io.gitlab.arturbosch.detekt")

    extensions.configure<org.jlleitschuh.gradle.ktlint.KtlintExtension> {
        android.set(true)
    }

    extensions.configure<io.gitlab.arturbosch.detekt.extensions.DetektExtension> {
        buildUponDefaultConfig = true
        config.setFrom(rootProject.file("config/detekt/detekt.yml"))
        parallel = true
    }

    tasks.withType<io.gitlab.arturbosch.detekt.Detekt>().configureEach {
        reports {
            html.required.set(true)
            xml.required.set(false)
            txt.required.set(false)
            sarif.required.set(false)
        }
    }
}
