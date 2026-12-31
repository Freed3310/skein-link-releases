package com.skeinlink.app

import androidx.activity.compose.BackHandler
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Image
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.PagerState
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.skeinlink.design.BrandMark
import com.skeinlink.design.LocalSkeinLinkDarkTheme
import com.skeinlink.design.SkeinLinkButton
import com.skeinlink.design.SkeinLinkGradientEnd
import com.skeinlink.design.SkeinLinkGradientStart
import com.skeinlink.design.SkeinLinkScreen
import kotlinx.coroutines.launch
import kotlin.math.abs

private data class OnboardingPage(
    val title: Int,
    val description: Int,
    val lightArt: Int,
    val darkArt: Int,
)

private val pages =
    listOf(
        OnboardingPage(
            R.string.onboarding_connection_title,
            R.string.onboarding_connection_description,
            R.drawable.onboarding_art_1_light,
            R.drawable.onboarding_art_1_dark,
        ),
        OnboardingPage(
            R.string.onboarding_exchange_title,
            R.string.onboarding_exchange_description,
            R.drawable.onboarding_art_2_light,
            R.drawable.onboarding_art_2_dark,
        ),
        OnboardingPage(
            R.string.onboarding_events_title,
            R.string.onboarding_events_description,
            R.drawable.onboarding_art_3_light,
            R.drawable.onboarding_art_3_dark,
        ),
        OnboardingPage(
            R.string.onboarding_media_title,
            R.string.onboarding_media_description,
            R.drawable.onboarding_art_4_light,
            R.drawable.onboarding_art_4_dark,
        ),
    )

@Composable
fun OnboardingScreen(onPairAMac: () -> Unit) {
    val pagerState = rememberPagerState(pageCount = { pages.size })
    val scope = rememberCoroutineScope()
    RestartIncompleteOnboardingOnReopen(pagerState)
    val darkTheme = LocalSkeinLinkDarkTheme.current
    BackHandler(enabled = pagerState.currentPage > 0) {
        scope.launch {
            pagerState.animateScrollToPage(
                pagerState.currentPage - 1,
                animationSpec = tween(durationMillis = 220, easing = FastOutSlowInEasing),
            )
        }
    }

    SkeinLinkScreen {
        Column(
            modifier =
                Modifier
                    .fillMaxSize()
                    .statusBarsPadding()
                    .navigationBarsPadding()
                    .padding(horizontal = 20.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Row(
                Modifier.fillMaxWidth().padding(top = 16.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                BrandMark(size = 34.dp)
                Text("Skein Link", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
            }
            OnboardingProgress(pagerState)
            Spacer(Modifier.height(18.dp))
            OnboardingPages(pagerState, darkTheme, Modifier.weight(1f).fillMaxWidth())
            OnboardingCta(isLastPage = pagerState.currentPage == pages.lastIndex) {
                if (pagerState.currentPage == pages.lastIndex) {
                    onPairAMac()
                } else {
                    scope.launch {
                        pagerState.animateScrollToPage(
                            pagerState.currentPage + 1,
                            animationSpec = tween(durationMillis = 320, easing = FastOutSlowInEasing),
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun OnboardingPages(
    pagerState: PagerState,
    darkTheme: Boolean,
    modifier: Modifier,
) {
    HorizontalPager(state = pagerState, modifier = modifier, pageSpacing = 16.dp) { pageIndex ->
        OnboardingPageContent(
            page = pages[pageIndex],
            darkTheme = darkTheme,
            modifier =
                Modifier.graphicsLayer {
                    val offset =
                        abs(pagerState.currentPage - pageIndex + pagerState.currentPageOffsetFraction)
                            .coerceIn(0f, 1f)
                    alpha = 1f - 0.2f * offset
                    scaleX = 1f - 0.03f * offset
                    scaleY = 1f - 0.03f * offset
                },
        )
    }
}

@Composable
private fun RestartIncompleteOnboardingOnReopen(pagerState: PagerState) {
    val lifecycleOwner = LocalLifecycleOwner.current
    val scope = rememberCoroutineScope()
    var wasStopped by remember { mutableStateOf(false) }

    LaunchedEffect(pagerState) { pagerState.scrollToPage(0) }
    DisposableEffect(lifecycleOwner, pagerState) {
        val observer =
            LifecycleEventObserver { _, event ->
                when (event) {
                    Lifecycle.Event.ON_STOP -> wasStopped = true
                    Lifecycle.Event.ON_START -> {
                        if (wasStopped) {
                            wasStopped = false
                            scope.launch { pagerState.scrollToPage(0) }
                        }
                    }
                    else -> Unit
                }
            }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }
}

@Composable
private fun OnboardingPageContent(
    page: OnboardingPage,
    darkTheme: Boolean,
    modifier: Modifier = Modifier,
) {
    Column(
        modifier = modifier.fillMaxSize().verticalScroll(rememberScrollState()),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Image(
            painter = painterResource(if (darkTheme) page.darkArt else page.lightArt),
            contentDescription = null,
            contentScale = ContentScale.FillBounds,
            modifier =
                Modifier
                    .fillMaxWidth()
                    .aspectRatio(372f / 468f)
                    .clip(RoundedCornerShape(26.dp))
                    .border(1.dp, MaterialTheme.colorScheme.outlineVariant, RoundedCornerShape(26.dp)),
        )
        Text(
            text = stringResource(page.title),
            modifier = Modifier.padding(top = 23.dp, start = 7.dp, end = 7.dp),
            style =
                MaterialTheme.typography.headlineMedium.copy(
                    fontSize = 25.sp,
                    lineHeight = 30.sp,
                    fontWeight = FontWeight.Bold,
                ),
            color = MaterialTheme.colorScheme.onBackground,
            textAlign = TextAlign.Center,
        )
        Text(
            text = stringResource(page.description),
            modifier = Modifier.padding(top = 11.dp, start = 7.dp, end = 7.dp, bottom = 8.dp),
            style = MaterialTheme.typography.bodyLarge.copy(fontSize = 15.sp, lineHeight = 21.sp),
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            textAlign = TextAlign.Center,
        )
    }
}

@Composable
private fun OnboardingCta(
    isLastPage: Boolean,
    onClick: () -> Unit,
) {
    SkeinLinkButton(
        onClick = onClick,
        modifier = Modifier.fillMaxWidth().padding(top = 20.dp, bottom = 16.dp),
    ) {
        Text(
            text = stringResource(if (isLastPage) R.string.onboarding_pair_a_mac else R.string.onboarding_next),
            style = MaterialTheme.typography.titleMedium.copy(fontSize = 16.sp, fontWeight = FontWeight.SemiBold),
        )
    }
}

@Composable
private fun OnboardingProgress(pagerState: PagerState) {
    val context = LocalContext.current
    val trackColor = MaterialTheme.colorScheme.surfaceContainerHighest
    val completedColor = MaterialTheme.colorScheme.primary.copy(alpha = 0.7f)
    val activeBrush = Brush.horizontalGradient(listOf(SkeinLinkGradientStart, SkeinLinkGradientEnd))
    Row(
        modifier =
            Modifier
                .fillMaxWidth()
                .padding(top = 25.dp, start = 4.dp, end = 4.dp)
                .semantics {
                    contentDescription =
                        context.getString(
                            R.string.onboarding_progress,
                            pagerState.currentPage + 1,
                            pages.size,
                        )
                },
        horizontalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        pages.forEachIndexed { index, _ ->
            Box(
                modifier =
                    Modifier
                        .weight(1f)
                        .height(4.dp)
                        .clip(RoundedCornerShape(6.dp))
                        .drawBehind {
                            val position = pagerState.currentPage + pagerState.currentPageOffsetFraction
                            val fill = (position - index + 1f).coerceIn(0f, 1f)
                            val activeAlpha = (1f - abs(position - index)).coerceIn(0f, 1f)
                            val filledSize = Size(size.width * fill, size.height)
                            drawRect(trackColor)
                            drawRect(completedColor, size = filledSize)
                            drawRect(activeBrush, size = filledSize, alpha = activeAlpha)
                        },
            )
        }
    }
}
