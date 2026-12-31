-keep,allowaccessmodification class androidx.activity.ComponentActivity {
  public androidx.lifecycle.Lifecycle getLifecycle();
}
-keep,allowaccessmodification class androidx.activity.compose.ComponentActivityKt {
  public static void setContent$default(androidx.activity.ComponentActivity, androidx.compose.runtime.CompositionContext, kotlin.jvm.functions.Function2, int, java.lang.Object);
}
-keep,allowaccessmodification @interface androidx.annotation.ChecksSdkIntAtLeast {
  public int api();
  public int extension();
}
-keep,allowaccessmodification @interface androidx.annotation.NonNull {
}
-keep,allowaccessmodification @interface androidx.annotation.Nullable {
}
-keep,allowaccessmodification @interface androidx.annotation.RequiresApi {
  public int value();
}
-keep,allowaccessmodification enum androidx.annotation.RestrictTo$Scope {
  androidx.annotation.RestrictTo$Scope LIBRARY;
  androidx.annotation.RestrictTo$Scope LIBRARY_GROUP;
}
-keep,allowaccessmodification @interface androidx.annotation.RestrictTo {
  public androidx.annotation.RestrictTo$Scope[] value();
}
-keep,allowaccessmodification @interface androidx.annotation.VisibleForTesting {
}
-keep,allowaccessmodification class androidx.compose.foundation.BorderStroke {
}
-keep,allowaccessmodification class androidx.compose.foundation.layout.BoxKt {
  public static androidx.compose.ui.layout.MeasurePolicy maybeCachedBoxMeasurePolicy(androidx.compose.ui.Alignment, boolean);
}
-keep,allowaccessmodification interface androidx.compose.foundation.layout.BoxScope {
}
-keep,allowaccessmodification class androidx.compose.foundation.layout.BoxScopeInstance {
  androidx.compose.foundation.layout.BoxScopeInstance INSTANCE;
}
-keep,allowaccessmodification class androidx.compose.foundation.layout.PaddingKt {
  public static androidx.compose.ui.Modifier padding(androidx.compose.ui.Modifier, androidx.compose.foundation.layout.PaddingValues);
  public static androidx.compose.ui.Modifier padding-VpY3zN4$default(androidx.compose.ui.Modifier, float, float, int, java.lang.Object);
}
-keep,allowaccessmodification interface androidx.compose.foundation.layout.PaddingValues {
}
-keep,allowaccessmodification class androidx.compose.foundation.layout.SizeKt {
  public static androidx.compose.ui.Modifier fillMaxSize$default(androidx.compose.ui.Modifier, float, int, java.lang.Object);
}
-keep,allowaccessmodification class androidx.compose.foundation.layout.WindowInsets$Companion {
}
-keep,allowaccessmodification interface androidx.compose.foundation.layout.WindowInsets {
  androidx.compose.foundation.layout.WindowInsets$Companion Companion;
}
-keep,allowaccessmodification class androidx.compose.foundation.layout.WindowInsetsKt {
  public static androidx.compose.foundation.layout.PaddingValues asPaddingValues(androidx.compose.foundation.layout.WindowInsets, androidx.compose.runtime.Composer, int);
}
-keep,allowaccessmodification class androidx.compose.foundation.layout.WindowInsets_androidKt {
  public static androidx.compose.foundation.layout.WindowInsets getStatusBars(androidx.compose.foundation.layout.WindowInsets$Companion, androidx.compose.runtime.Composer, int);
}
-keep,allowaccessmodification interface androidx.compose.foundation.text.TextAutoSize {
}
-keep,allowaccessmodification class androidx.compose.material3.ColorScheme {
}
-keep,allowaccessmodification class androidx.compose.material3.MaterialThemeKt {
  public static void MaterialTheme(androidx.compose.material3.ColorScheme, androidx.compose.material3.Shapes, androidx.compose.material3.Typography, kotlin.jvm.functions.Function2, androidx.compose.runtime.Composer, int, int);
}
-keep,allowaccessmodification class androidx.compose.material3.Shapes {
}
-keep,allowaccessmodification class androidx.compose.material3.SurfaceKt {
  public static void Surface-T9BRK9s(androidx.compose.ui.Modifier, androidx.compose.ui.graphics.Shape, long, long, float, float, androidx.compose.foundation.BorderStroke, kotlin.jvm.functions.Function2, androidx.compose.runtime.Composer, int, int);
}
-keep,allowaccessmodification class androidx.compose.material3.TextKt {
  public static void Text-Nvy7gAk(java.lang.String, androidx.compose.ui.Modifier, long, androidx.compose.foundation.text.TextAutoSize, long, androidx.compose.ui.text.font.FontStyle, androidx.compose.ui.text.font.FontWeight, androidx.compose.ui.text.font.FontFamily, long, androidx.compose.ui.text.style.TextDecoration, androidx.compose.ui.text.style.TextAlign, long, int, boolean, int, int, kotlin.jvm.functions.Function1, androidx.compose.ui.text.TextStyle, androidx.compose.runtime.Composer, int, int, int);
}
-keep,allowaccessmodification class androidx.compose.material3.Typography {
}
-keep,allowaccessmodification interface androidx.compose.runtime.Applier {
}
-keep,allowaccessmodification @interface androidx.compose.runtime.Composable {
}
-keep,allowaccessmodification @interface androidx.compose.runtime.ComposableTarget {
  public java.lang.String applier();
}
-keep,allowaccessmodification class androidx.compose.runtime.ComposablesKt {
  public static long getCurrentCompositeKeyHashCode(androidx.compose.runtime.Composer, int);
  public static void invalidApplier();
}
-keep,allowaccessmodification class androidx.compose.runtime.Composer$Companion {
  public java.lang.Object getEmpty();
}
-keep,allowaccessmodification interface androidx.compose.runtime.Composer {
  public boolean changed(java.lang.Object);
  public boolean changedInstance(java.lang.Object);
  public void createNode(kotlin.jvm.functions.Function0);
  public void endNode();
  public androidx.compose.runtime.Applier getApplier();
  public androidx.compose.runtime.CompositionLocalMap getCurrentCompositionLocalMap();
  public boolean getInserting();
  public java.lang.Object rememberedValue();
  public boolean shouldExecute(boolean, int);
  public void skipToGroupEnd();
  public void startReusableNode();
  public void updateRememberedValue(java.lang.Object);
  public void useNode();
  androidx.compose.runtime.Composer$Companion Companion;
}
-keep,allowaccessmodification class androidx.compose.runtime.ComposerKt {
  public static boolean isTraceInProgress();
  public static void sourceInformation(androidx.compose.runtime.Composer, java.lang.String);
  public static void sourceInformationMarkerEnd(androidx.compose.runtime.Composer);
  public static void sourceInformationMarkerStart(androidx.compose.runtime.Composer, int, java.lang.String);
  public static void traceEventEnd();
  public static void traceEventStart(int, int, int, java.lang.String);
}
-keep,allowaccessmodification class androidx.compose.runtime.CompositionContext {
}
-keep,allowaccessmodification interface androidx.compose.runtime.CompositionLocalMap {
}
-keep,allowaccessmodification interface androidx.compose.runtime.DisposableEffectResult {
  public void dispose();
}
-keep,allowaccessmodification class androidx.compose.runtime.DisposableEffectScope$onDispose$1 {
}
-keep,allowaccessmodification class androidx.compose.runtime.DisposableEffectScope {
}
-keep,allowaccessmodification class androidx.compose.runtime.EffectsKt {
  public static void DisposableEffect(java.lang.Object, kotlin.jvm.functions.Function1, androidx.compose.runtime.Composer, int);
  public static void SideEffect(kotlin.jvm.functions.Function0, androidx.compose.runtime.Composer, int);
}
-keep,allowaccessmodification interface androidx.compose.runtime.MutableState {
  public java.lang.Object getValue();
  public void setValue(java.lang.Object);
}
-keep,allowaccessmodification interface androidx.compose.runtime.SnapshotMutationPolicy {
}
-keep,allowaccessmodification class androidx.compose.runtime.SnapshotStateKt {
  public static androidx.compose.runtime.State collectAsState(kotlinx.coroutines.flow.StateFlow, kotlin.coroutines.CoroutineContext, androidx.compose.runtime.Composer, int, int);
  public static androidx.compose.runtime.MutableState mutableStateOf$default(java.lang.Object, androidx.compose.runtime.SnapshotMutationPolicy, int, java.lang.Object);
}
-keep,allowaccessmodification interface androidx.compose.runtime.State {
  public java.lang.Object getValue();
}
-keep,allowaccessmodification class androidx.compose.runtime.Updater {
  public static androidx.compose.runtime.Composer constructor-impl(androidx.compose.runtime.Composer);
  public static void reconcile-impl(androidx.compose.runtime.Composer, kotlin.jvm.functions.Function1);
  public static void set-impl(androidx.compose.runtime.Composer, java.lang.Object, kotlin.jvm.functions.Function2);
}
-keep,allowaccessmodification interface androidx.compose.runtime.internal.ComposableLambda {
}
-keep,allowaccessmodification class androidx.compose.runtime.internal.ComposableLambdaKt {
  public static androidx.compose.runtime.internal.ComposableLambda composableLambdaInstance(int, boolean, java.lang.Object);
  public static androidx.compose.runtime.internal.ComposableLambda rememberComposableLambda(int, boolean, java.lang.Object, androidx.compose.runtime.Composer, int);
}
-keep,allowaccessmodification @interface androidx.compose.runtime.internal.FunctionKeyMeta {
  public int endOffset();
  public int key();
  public int startOffset();
}
-keep,allowaccessmodification @interface androidx.compose.runtime.internal.StabilityInferred {
  public int parameters();
}
-keep,allowaccessmodification class androidx.compose.ui.Alignment$Companion {
  public androidx.compose.ui.Alignment getTopStart();
}
-keep,allowaccessmodification interface androidx.compose.ui.Alignment {
  androidx.compose.ui.Alignment$Companion Companion;
}
-keep,allowaccessmodification class androidx.compose.ui.ComposedModifierKt {
  public static androidx.compose.ui.Modifier materializeModifier(androidx.compose.runtime.Composer, androidx.compose.ui.Modifier);
}
-keep,allowaccessmodification class androidx.compose.ui.Modifier$Companion {
}
-keep,allowaccessmodification interface androidx.compose.ui.Modifier {
  androidx.compose.ui.Modifier$Companion Companion;
}
-keep,allowaccessmodification interface androidx.compose.ui.graphics.Shape {
}
-keep,allowaccessmodification interface androidx.compose.ui.layout.MeasurePolicy {
}
-keep,allowaccessmodification class androidx.compose.ui.node.ComposeUiNode$Companion {
  public kotlin.jvm.functions.Function1 getApplyOnDeactivatedNodeAssertion();
  public kotlin.jvm.functions.Function0 getConstructor();
  public kotlin.jvm.functions.Function2 getSetCompositeKeyHash();
  public kotlin.jvm.functions.Function2 getSetMeasurePolicy();
  public kotlin.jvm.functions.Function2 getSetModifier();
  public kotlin.jvm.functions.Function2 getSetResolvedCompositionLocals();
}
-keep,allowaccessmodification interface androidx.compose.ui.node.ComposeUiNode {
  androidx.compose.ui.node.ComposeUiNode$Companion Companion;
}
-keep,allowaccessmodification class androidx.compose.ui.text.TextStyle {
}
-keep,allowaccessmodification class androidx.compose.ui.text.font.FontFamily {
}
-keep,allowaccessmodification class androidx.compose.ui.text.font.FontStyle {
}
-keep,allowaccessmodification class androidx.compose.ui.text.font.FontWeight {
}
-keep,allowaccessmodification class androidx.compose.ui.text.style.TextAlign {
}
-keep,allowaccessmodification class androidx.compose.ui.text.style.TextDecoration {
}
-keep,allowaccessmodification class androidx.compose.ui.unit.Dp {
  public static float constructor-impl(float);
}
-keep,allowaccessmodification class androidx.core.content.FileProvider {
  public static android.net.Uri getUriForFile(android.content.Context, java.lang.String, java.io.File);
}
-keep,allowaccessmodification enum androidx.lifecycle.Lifecycle$State {
  public boolean isAtLeast(androidx.lifecycle.Lifecycle$State);
  androidx.lifecycle.Lifecycle$State STARTED;
}
-keep,allowaccessmodification class androidx.lifecycle.Lifecycle {
  public androidx.lifecycle.Lifecycle$State getCurrentState();
}
-keep,allowaccessmodification class androidx.tracing.Trace {
  public static void beginSection(java.lang.String);
  public static void endSection();
  public static void forceEnableAppTracing();
}
-keep,allowaccessmodification @interface com.google.errorprone.annotations.CanIgnoreReturnValue {
}
-keep,allowaccessmodification @interface com.google.errorprone.annotations.InlineMe {
  public java.lang.String replacement();
}
-keep,allowaccessmodification @interface com.google.errorprone.annotations.MustBeClosed {
}
-keep,allowaccessmodification class com.skeinlink.app.ConnectionReconnectRequests {
  public com.skeinlink.core.transport.ReconnectSignal getSignal();
  com.skeinlink.app.ConnectionReconnectRequests INSTANCE;
}
-keep,allowaccessmodification class com.skeinlink.app.DocumentScanFilesKt {
  public static java.lang.Object copyDocumentPdf(android.content.Context, android.net.Uri, java.lang.String, kotlin.coroutines.Continuation);
  public static java.io.File documentScanFile(android.content.Context, java.lang.String);
}
-keep,allowaccessmodification class com.skeinlink.app.HomeFileAvailabilityKt {
  public static java.lang.Object homeFileIsAvailable(android.content.Context, java.lang.String, kotlin.coroutines.Continuation);
}
-keep,allowaccessmodification class com.skeinlink.app.HomeFilePreviewLoader {
  public java.lang.Object load(android.content.Context, com.skeinlink.features.files.FileTransferItem, int, kotlin.coroutines.Continuation);
  com.skeinlink.app.HomeFilePreviewLoader INSTANCE;
}
-keep,allowaccessmodification class com.skeinlink.app.HomeFilesOverviewKt {
  public static void HomeFilesOverview-hGBTI10(java.lang.String, java.util.List, kotlin.jvm.functions.Function0, float, kotlin.jvm.functions.Function1, kotlin.jvm.functions.Function0, androidx.compose.runtime.Composer, int);
}
-keep,allowaccessmodification class com.skeinlink.app.HomePaletteKt {
  public static void HomeDesignTheme(kotlin.jvm.functions.Function2, androidx.compose.runtime.Composer, int);
}
-keep,allowaccessmodification class com.skeinlink.app.HomeScreenData {
  public com.skeinlink.core.transport.ConnectionState getConnectionState();
  public java.util.List getHistoryEntries();
  public java.lang.Integer getPeerBatteryLevel();
}
-keep,allowaccessmodification class com.skeinlink.app.MainActivity {
}
-keep,allowaccessmodification class com.skeinlink.app.MainActivityKt {
  public static com.skeinlink.app.HomeScreenData rememberHomeScreenData(android.content.Context, androidx.compose.runtime.Composer, int);
}
-keep,allowaccessmodification class com.skeinlink.app.R$mipmap {
  int ic_launcher;
  int ic_launcher_round;
}
-keep,allowaccessmodification class com.skeinlink.app.R$string {
  int home_files_clear;
}
-keep,allowaccessmodification class com.skeinlink.app.R {
}
-keep,allowaccessmodification enum com.skeinlink.core.transport.ConnectionState {
  com.skeinlink.core.transport.ConnectionState CONNECTED;
  com.skeinlink.core.transport.ConnectionState DISCONNECTED;
}
-keep,allowaccessmodification class com.skeinlink.core.transport.ConnectionStateHolder {
  public kotlinx.coroutines.flow.StateFlow getCurrent();
  public void set(com.skeinlink.core.transport.ConnectionState);
  com.skeinlink.core.transport.ConnectionStateHolder INSTANCE;
}
-keep,allowaccessmodification class com.skeinlink.core.transport.PeerBatteryHolder {
  public kotlinx.coroutines.flow.StateFlow getCharging();
  public kotlinx.coroutines.flow.StateFlow getCurrent();
  public void set(java.lang.Integer, java.lang.Boolean);
  com.skeinlink.core.transport.PeerBatteryHolder INSTANCE;
}
-keep,allowaccessmodification class com.skeinlink.core.transport.ReconnectSignal {
  public kotlinx.coroutines.flow.StateFlow getRequests();
}
-keep,allowaccessmodification enum com.skeinlink.features.clipboard.history.ClipboardHistoryContentType {
  com.skeinlink.features.clipboard.history.ClipboardHistoryContentType IMAGE;
}
-keep,allowaccessmodification class com.skeinlink.features.clipboard.history.ClipboardHistoryEntity {
  public <init>(java.lang.String, java.lang.String, com.skeinlink.features.clipboard.history.ClipboardHistoryContentType, byte[], java.lang.String, java.lang.String, com.skeinlink.features.clipboard.history.ClipboardSource, long, java.lang.String, java.lang.String, java.lang.Long, int, kotlin.jvm.internal.DefaultConstructorMarker);
  public static com.skeinlink.features.clipboard.history.ClipboardHistoryEntity copy$default(com.skeinlink.features.clipboard.history.ClipboardHistoryEntity, java.lang.String, java.lang.String, com.skeinlink.features.clipboard.history.ClipboardHistoryContentType, byte[], java.lang.String, java.lang.String, com.skeinlink.features.clipboard.history.ClipboardSource, long, java.lang.String, java.lang.String, java.lang.Long, int, java.lang.Object);
  public long getCreatedAt();
  public byte[] getImagePreview();
  public java.lang.String getText();
}
-keep,allowaccessmodification class com.skeinlink.features.clipboard.history.ClipboardHistoryRepository$Companion {
  public com.skeinlink.features.clipboard.history.ClipboardHistoryRepository getInstance(android.content.Context);
}
-keep,allowaccessmodification class com.skeinlink.features.clipboard.history.ClipboardHistoryRepository {
  public static java.lang.Object addEntry$default(com.skeinlink.features.clipboard.history.ClipboardHistoryRepository, java.lang.String, com.skeinlink.features.clipboard.history.ClipboardSource, java.lang.String, java.lang.String, long, kotlin.coroutines.Continuation, int, java.lang.Object);
  public kotlinx.coroutines.flow.Flow getHistory();
  com.skeinlink.features.clipboard.history.ClipboardHistoryRepository$Companion Companion;
}
-keep,allowaccessmodification enum com.skeinlink.features.clipboard.history.ClipboardSource {
  com.skeinlink.features.clipboard.history.ClipboardSource LOCAL;
  com.skeinlink.features.clipboard.history.ClipboardSource REMOTE;
}
-keep,allowaccessmodification class com.skeinlink.features.clipboard.ui.ClipboardDeviceNames {
}
-keep,allowaccessmodification class com.skeinlink.features.clipboard.ui.ClipboardHistoryScreenKt {
  public static void ClipboardHistorySection-PfoAEA0(java.util.List, kotlin.jvm.functions.Function1, kotlin.jvm.functions.Function0, kotlin.jvm.functions.Function1, androidx.compose.ui.Modifier, float, com.skeinlink.features.clipboard.ui.ClipboardDeviceNames, androidx.compose.runtime.Composer, int, int);
}
-keep,allowaccessmodification enum com.skeinlink.features.files.FileTransferDirection {
  com.skeinlink.features.files.FileTransferDirection RECEIVED;
  com.skeinlink.features.files.FileTransferDirection SENT;
}
-keep,allowaccessmodification class com.skeinlink.features.files.FileTransferItem {
  public <init>(java.lang.String, java.lang.String, java.lang.String, long, com.skeinlink.features.files.FileTransferDirection, java.lang.String, float, com.skeinlink.features.files.FileTransferState, long, java.lang.String, java.lang.String, java.lang.String, java.lang.String, java.lang.String, java.lang.String, int, kotlin.jvm.internal.DefaultConstructorMarker);
  public static com.skeinlink.features.files.FileTransferItem copy$default(com.skeinlink.features.files.FileTransferItem, java.lang.String, java.lang.String, java.lang.String, long, com.skeinlink.features.files.FileTransferDirection, java.lang.String, float, com.skeinlink.features.files.FileTransferState, long, java.lang.String, java.lang.String, java.lang.String, java.lang.String, java.lang.String, java.lang.String, int, java.lang.Object);
  public java.lang.String getId();
  public com.skeinlink.features.files.FileTransferState getState();
}
-keep,allowaccessmodification class com.skeinlink.features.files.FileTransferModelsKt {
  public static boolean isUnfinished(com.skeinlink.features.files.FileTransferState);
}
-keep,allowaccessmodification enum com.skeinlink.features.files.FileTransferState {
  com.skeinlink.features.files.FileTransferState COMPLETED;
  com.skeinlink.features.files.FileTransferState IN_PROGRESS;
  com.skeinlink.features.files.FileTransferState WAITING;
}
-keep,allowaccessmodification class com.skeinlink.features.files.SyncFolderChangeObserver {
  public <init>(android.content.ContentResolver, android.net.Uri, kotlin.jvm.functions.Function0);
  public void close();
}
-keep,allowaccessmodification class kotlin.KotlinNothingValueException {
  public <init>();
}
-keep,allowaccessmodification interface kotlin.Lazy {
  public java.lang.Object getValue();
}
-keep,allowaccessmodification class kotlin.LazyKt {
}
-keep,allowaccessmodification class kotlin.LazyKt__LazyJVMKt {
  public static kotlin.Lazy lazy(kotlin.jvm.functions.Function0);
}
-keep,allowaccessmodification @interface kotlin.Metadata {
  public java.lang.String[] d1();
  public java.lang.String[] d2();
  public int k();
  public int[] mv();
  public int xi();
}
-keep,allowaccessmodification class kotlin.Result$Companion {
}
-keep,allowaccessmodification class kotlin.Result {
  public static java.lang.Object constructor-impl(java.lang.Object);
  public static boolean isFailure-impl(java.lang.Object);
  kotlin.Result$Companion Companion;
}
-keep,allowaccessmodification class kotlin.ResultKt {
  public static java.lang.Object createFailure(java.lang.Throwable);
  public static void throwOnFailure(java.lang.Object);
}
-keep,allowaccessmodification class kotlin.Unit {
  kotlin.Unit INSTANCE;
}
-keep,allowaccessmodification class kotlin.collections.CollectionsKt {
}
-keep,allowaccessmodification class kotlin.collections.CollectionsKt__CollectionsJVMKt {
  public static java.util.List listOf(java.lang.Object);
}
-keep,allowaccessmodification class kotlin.collections.CollectionsKt__CollectionsKt {
  public static java.util.List listOf(java.lang.Object[]);
}
-keep,allowaccessmodification class kotlin.collections.CollectionsKt__IterablesKt {
  public static int collectionSizeOrDefault(java.lang.Iterable, int);
}
-keep,allowaccessmodification class kotlin.collections.CollectionsKt___CollectionsKt {
  public static java.util.List distinct(java.lang.Iterable);
}
-keep,allowaccessmodification interface kotlin.coroutines.Continuation {
}
-keep,allowaccessmodification interface kotlin.coroutines.CoroutineContext {
}
-keep,allowaccessmodification class kotlin.coroutines.intrinsics.IntrinsicsKt {
}
-keep,allowaccessmodification class kotlin.coroutines.intrinsics.IntrinsicsKt__IntrinsicsKt {
  public static java.lang.Object getCOROUTINE_SUSPENDED();
}
-keep,allowaccessmodification class kotlin.coroutines.jvm.internal.Boxing {
  public static java.lang.Integer boxInt(int);
}
-keep,allowaccessmodification @interface kotlin.coroutines.jvm.internal.DebugMetadata {
  public java.lang.String c();
  public java.lang.String f();
  public int[] i();
  public int[] l();
  public java.lang.String m();
  public java.lang.String[] n();
  public int[] nl();
  public java.lang.String[] s();
  public int v();
}
-keep,allowaccessmodification class kotlin.coroutines.jvm.internal.SpillingKt {
  public static java.lang.Object nullOutSpilledVariable(java.lang.Object);
}
-keep,allowaccessmodification class kotlin.coroutines.jvm.internal.SuspendLambda {
  public <init>(int, kotlin.coroutines.Continuation);
  public kotlin.coroutines.Continuation create(java.lang.Object, kotlin.coroutines.Continuation);
  protected java.lang.Object invokeSuspend(java.lang.Object);
}
-keep,allowaccessmodification class kotlin.io.CloseableKt {
  public static void closeFinally(java.io.Closeable, java.lang.Throwable);
}
-keep,allowaccessmodification class kotlin.io.FilesKt {
}
-keep,allowaccessmodification class kotlin.io.FilesKt__FileReadWriteKt {
  public static byte[] readBytes(java.io.File);
  public static void writeBytes(java.io.File, byte[]);
  public static void writeText$default(java.io.File, java.lang.String, java.nio.charset.Charset, int, java.lang.Object);
}
-keep,allowaccessmodification class kotlin.io.FilesKt__UtilsKt {
  public static java.io.File resolve(java.io.File, java.lang.String);
}
-keep,allowaccessmodification class kotlin.jdk7.AutoCloseableKt {
  public static void closeFinally(java.lang.AutoCloseable, java.lang.Throwable);
}
-keep,allowaccessmodification @interface kotlin.jvm.JvmField {
}
-keep,allowaccessmodification @interface kotlin.jvm.JvmStatic {
}
-keep,allowaccessmodification interface kotlin.jvm.functions.Function0 {
  public java.lang.Object invoke();
}
-keep,allowaccessmodification interface kotlin.jvm.functions.Function1 {
  public java.lang.Object invoke(java.lang.Object);
}
-keep,allowaccessmodification interface kotlin.jvm.functions.Function2 {
  public java.lang.Object invoke(java.lang.Object, java.lang.Object);
}
-keep,allowaccessmodification class kotlin.jvm.internal.DefaultConstructorMarker {
}
-keep,allowaccessmodification class kotlin.jvm.internal.Intrinsics {
  public static boolean areEqual(java.lang.Object, java.lang.Object);
  public static void checkNotNull(java.lang.Object);
  public static void checkNotNull(java.lang.Object, java.lang.String);
  public static void checkNotNullExpressionValue(java.lang.Object, java.lang.String);
  public static void checkNotNullParameter(java.lang.Object, java.lang.String);
}
-keep,allowaccessmodification class kotlin.jvm.internal.Lambda {
  public <init>(int);
}
-keep,allowaccessmodification class kotlin.jvm.internal.Ref$ObjectRef {
  public <init>();
  java.lang.Object element;
}
-keep,allowaccessmodification class kotlin.jvm.internal.Ref {
}
-keep,allowaccessmodification @interface kotlin.jvm.internal.SourceDebugExtension {
  public java.lang.String[] value();
}
-keep,allowaccessmodification class kotlin.text.StringsKt {
}
-keep,allowaccessmodification class kotlin.text.StringsKt__StringsJVMKt {
  public static boolean endsWith$default(java.lang.String, java.lang.String, boolean, int, java.lang.Object);
}
-keep,allowaccessmodification class kotlinx.coroutines.BuildersKt {
  public static kotlinx.coroutines.Job launch$default(kotlinx.coroutines.CoroutineScope, kotlin.coroutines.CoroutineContext, kotlinx.coroutines.CoroutineStart, kotlin.jvm.functions.Function2, int, java.lang.Object);
  public static java.lang.Object runBlocking$default(kotlin.coroutines.CoroutineContext, kotlin.jvm.functions.Function2, int, java.lang.Object);
}
-keep,allowaccessmodification class kotlinx.coroutines.CoroutineDispatcher {
}
-keep,allowaccessmodification interface kotlinx.coroutines.CoroutineScope {
}
-keep,allowaccessmodification class kotlinx.coroutines.CoroutineScopeKt {
  public static kotlinx.coroutines.CoroutineScope CoroutineScope(kotlin.coroutines.CoroutineContext);
  public static void cancel$default(kotlinx.coroutines.CoroutineScope, java.util.concurrent.CancellationException, int, java.lang.Object);
}
-keep,allowaccessmodification enum kotlinx.coroutines.CoroutineStart {
}
-keep,allowaccessmodification class kotlinx.coroutines.Dispatchers {
  public static kotlinx.coroutines.CoroutineDispatcher getDefault();
}
-keep,allowaccessmodification interface kotlinx.coroutines.Job {
}
-keep,allowaccessmodification interface kotlinx.coroutines.flow.Flow {
}
-keep,allowaccessmodification interface kotlinx.coroutines.flow.FlowCollector {
  public java.lang.Object emit(java.lang.Object, kotlin.coroutines.Continuation);
}
-keep,allowaccessmodification class kotlinx.coroutines.flow.FlowKt {
  public static java.lang.Object first(kotlinx.coroutines.flow.Flow, kotlin.coroutines.Continuation);
}
-keep,allowaccessmodification interface kotlinx.coroutines.flow.MutableSharedFlow {
  public kotlinx.coroutines.flow.StateFlow getSubscriptionCount();
}
-keep,allowaccessmodification interface kotlinx.coroutines.flow.MutableStateFlow {
}
-keep,allowaccessmodification interface kotlinx.coroutines.flow.SharedFlow {
  public java.lang.Object collect(kotlinx.coroutines.flow.FlowCollector, kotlin.coroutines.Continuation);
}
-keep,allowaccessmodification interface kotlinx.coroutines.flow.StateFlow {
  public java.lang.Object getValue();
}
-keep,allowaccessmodification @interface org.jetbrains.annotations.NotNull {
}
-keep,allowaccessmodification @interface org.jetbrains.annotations.Nullable {
}
