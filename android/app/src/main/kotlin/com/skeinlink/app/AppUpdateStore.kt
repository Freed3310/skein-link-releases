package com.skeinlink.app

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONException
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URI

internal const val APP_RELEASE_REPOSITORY = "https://github.com/Freed3310/skein-link-releases"
internal const val APP_RELEASES_PAGE = "$APP_RELEASE_REPOSITORY/releases"
private const val LATEST_RELEASE_API = "https://api.github.com/repos/Freed3310/skein-link-releases/releases/latest"
private const val UPDATE_TIMEOUT_MS = 5_000
private val stableVersionPattern = Regex("""[vV]?(\d+)\.(\d+)\.(\d+)(?:\+[0-9A-Za-z.-]+)?""")

internal sealed interface AppUpdateResult {
    data class Available(
        val tag: String,
    ) : AppUpdateResult {
        val version: String get() = tag.removePrefix("v").removePrefix("V")
        val url: String get() = "$APP_RELEASES_PAGE/tag/$tag"
    }

    data object UpToDate : AppUpdateResult

    data object NoPublishedRelease : AppUpdateResult

    data class RateLimited(
        val retryAt: Long,
    ) : AppUpdateResult

    data object Unavailable : AppUpdateResult
}

internal data class AppUpdateState(
    val available: AppUpdateResult.Available? = null,
    val notice: AppUpdateResult? = null,
    val checkingManually: Boolean = false,
)

internal class AppUpdateStore(
    private val scope: CoroutineScope,
    private val fetch: suspend () -> AppUpdateResult,
) {
    private val mutableState = MutableStateFlow(AppUpdateState())
    val state = mutableState.asStateFlow()
    private var started = false
    private var checking = false
    private var limit: AppUpdateResult.RateLimited? = null

    fun checkOnLaunch() {
        if (started) return
        started = true
        check(manual = false)
    }

    fun checkManually() = check(manual = true)

    fun dismissNotice() {
        mutableState.value = mutableState.value.copy(notice = null)
    }

    private fun check(manual: Boolean) {
        if (manual) mutableState.value = mutableState.value.copy(checkingManually = true)
        if (checking) return
        checking = true
        scope.launch {
            val result = limit?.takeIf { it.retryAt > System.currentTimeMillis() / 1000 } ?: fetch()
            limit = result as? AppUpdateResult.RateLimited
            val previous = mutableState.value
            checking = false
            mutableState.value =
                AppUpdateState(
                    available =
                        when (result) {
                            is AppUpdateResult.Available -> result
                            AppUpdateResult.Unavailable, is AppUpdateResult.RateLimited -> previous.available
                            else -> null
                        },
                    notice = result.takeIf { previous.checkingManually || it is AppUpdateResult.Available },
                )
        }
    }

    companion object {
        val shared = AppUpdateStore(CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate), ::fetchAppUpdate)
    }
}

private suspend fun fetchAppUpdate(): AppUpdateResult =
    withContext(Dispatchers.IO) {
        val connection = URI.create(LATEST_RELEASE_API).toURL().openConnection() as HttpURLConnection
        try {
            connection.connectTimeout = UPDATE_TIMEOUT_MS
            connection.readTimeout = UPDATE_TIMEOUT_MS
            connection.instanceFollowRedirects = false
            connection.useCaches = false
            connection.setRequestProperty("Accept", "application/vnd.github+json")
            connection.setRequestProperty("User-Agent", "SkeinLink")
            val status = connection.responseCode
            val body =
                when (status) {
                    HttpURLConnection.HTTP_OK -> connection.inputStream.bufferedReader().use { it.readText() }
                    HttpURLConnection.HTTP_FORBIDDEN ->
                        connection.errorStream
                            ?.bufferedReader()
                            ?.use { it.readText() }
                            .orEmpty()
                    else -> ""
                }
            appUpdateResult(
                status,
                body,
                BuildConfig.VERSION_NAME,
                remaining = connection.getHeaderField("X-RateLimit-Remaining"),
                retryAfter = connection.getHeaderField("Retry-After"),
                reset = connection.getHeaderField("X-RateLimit-Reset"),
            )
        } catch (_: IOException) {
            AppUpdateResult.Unavailable
        } finally {
            connection.disconnect()
        }
    }

internal fun appUpdateResult(
    status: Int,
    body: String,
    installedVersion: String,
    remaining: String? = null,
    retryAfter: String? = null,
    reset: String? = null,
): AppUpdateResult {
    val limited = remaining == "0" || retryAfter != null || body.contains("rate limit", ignoreCase = true)
    if (status == 429 || (status == HttpURLConnection.HTTP_FORBIDDEN && limited)) {
        val now = System.currentTimeMillis() / 1000
        val delay = retryAfter?.toIntOrNull()?.takeIf { it > 0 }
        val until = reset?.toLongOrNull()?.takeIf { remaining == "0" && it > now }
        val retryAt = listOfNotNull(until, delay?.let { now + it }).maxOrNull() ?: (now + 60)
        return AppUpdateResult.RateLimited(retryAt)
    }
    return when (status) {
        HttpURLConnection.HTTP_NOT_FOUND -> AppUpdateResult.NoPublishedRelease
        HttpURLConnection.HTTP_OK -> publishedAppUpdate(body, installedVersion)
        else -> AppUpdateResult.Unavailable
    }
}

private fun publishedAppUpdate(
    body: String,
    installedVersion: String,
): AppUpdateResult =
    try {
        val release = JSONObject(body)
        val tag = release.optString("tag_name")
        val remote = versionComponents(tag)
        val installed = versionComponents(installedVersion)
        when {
            release.optBoolean("draft") || release.optBoolean("prerelease") -> AppUpdateResult.NoPublishedRelease
            remote == null || installed == null -> AppUpdateResult.Unavailable
            else -> {
                val firstDifference = remote.zip(installed).firstOrNull { (a, b) -> a != b }
                if (firstDifference != null && firstDifference.first > firstDifference.second) {
                    AppUpdateResult.Available(tag)
                } else {
                    AppUpdateResult.UpToDate
                }
            }
        }
    } catch (_: JSONException) {
        AppUpdateResult.Unavailable
    }

private fun versionComponents(version: String): List<Long>? =
    stableVersionPattern
        .matchEntire(version)
        ?.groupValues
        ?.drop(1)
        ?.map { it.toLongOrNull() ?: return null }
