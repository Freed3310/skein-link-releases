import SwiftUI

private struct ExpandedRedesignChoiceKey: EnvironmentKey {
    static let defaultValue: Binding<UUID?>? = nil
}

private struct RedesignUIKey: EnvironmentKey {
    static let defaultValue = false
}

private struct SettingsUIKey: EnvironmentKey {
    static let defaultValue = false
}

private struct SettingsChoiceTitleKey: EnvironmentKey {
    static let defaultValue: LocalizedStringKey? = nil
}

private struct RedesignRowCornerRadiusKey: EnvironmentKey {
    static let defaultValue: CGFloat = 13
}

private struct FloatingNavigationInsetKey: EnvironmentKey {
    static let defaultValue: CGFloat = 0
}

struct FloatingNavigationHeightKey: PreferenceKey {
    static var defaultValue: CGFloat = 68
    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) { value = nextValue() }
}

extension EnvironmentValues {
    var floatingNavigationInset: CGFloat {
        get { self[FloatingNavigationInsetKey.self] }
        set { self[FloatingNavigationInsetKey.self] = newValue }
    }

    var skeinLinkSettingsUI: Bool {
        get { self[SettingsUIKey.self] }
        set { self[SettingsUIKey.self] = newValue }
    }
    var settingsChoiceTitle: LocalizedStringKey? {
        get { self[SettingsChoiceTitleKey.self] }
        set { self[SettingsChoiceTitleKey.self] = newValue }
    }
    var expandedRedesignChoice: Binding<UUID?>? {
        get { self[ExpandedRedesignChoiceKey.self] }
        set { self[ExpandedRedesignChoiceKey.self] = newValue }
    }
    var skeinLinkRedesignUI: Bool {
        get { self[RedesignUIKey.self] }
        set { self[RedesignUIKey.self] = newValue }
    }
    var redesignRowCornerRadius: CGFloat {
        get { self[RedesignRowCornerRadiusKey.self] }
        set { self[RedesignRowCornerRadiusKey.self] = newValue }
    }
}

enum SkeinLinkUILocalization {
    static func string(_ key: String, locale: Locale) -> String {
        String(localized: String.LocalizationValue(key), bundle: bundle(for: locale), locale: locale)
    }

    static func bundle(for locale: Locale) -> Bundle {
        guard let language = locale.language.languageCode?.identifier,
              let path = Bundle.main.path(forResource: language, ofType: "lproj"),
              let bundle = Bundle(path: path) else { return .main }
        return bundle
    }
}

enum RedesignMotion {
    static let hover = Animation.timingCurve(0.2, 0.8, 0.2, 1, duration: 0.24)
    static let panel = Animation.timingCurve(0.2, 0.7, 0.2, 1, duration: 0.22)
    static let page = Animation.easeOut(duration: 0.2)
}

struct RedesignButtonStyle: ButtonStyle {
    var cornerRadius: CGFloat = 12
    var primary = false
    var hoverOpacity: Double = 0.06
    var pressedOpacity: Double = 0.12
    var highlightBehindContent = false

    func makeBody(configuration: Configuration) -> some View {
        Surface(configuration: configuration, cornerRadius: cornerRadius, primary: primary, hoverOpacity: hoverOpacity, pressedOpacity: pressedOpacity, highlightBehindContent: highlightBehindContent)
    }

    private struct Surface: View {
        let configuration: ButtonStyleConfiguration
        let cornerRadius: CGFloat
        let primary: Bool
        let hoverOpacity: Double
        let pressedOpacity: Double
        let highlightBehindContent: Bool
        @State private var hovering = false
        @Environment(\.isEnabled) private var enabled
        @Environment(\.accessibilityReduceMotion) private var reduceMotion
        @Environment(\.isFocused) private var focused

        var body: some View {
            let shape = RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
            let highlight = enabled && !primary ? (configuration.isPressed ? pressedOpacity : hovering ? hoverOpacity : 0) : 0
            configuration.label
                .background {
                    shape.fill(SkeinLinkPalette.onSurface.opacity(highlightBehindContent ? highlight : 0))
                }
                .overlay {
                    shape.fill(SkeinLinkPalette.onSurface.opacity(highlightBehindContent ? 0 : highlight))
                    .allowsHitTesting(false)
                }
                .contentShape(shape)
                .overlay {
                    shape.inset(by: 1).stroke(SkeinLinkPalette.selectionInk, lineWidth: 2)
                        .opacity(focused ? 1 : 0).allowsHitTesting(false)
                }
                .onHover { hovering = $0 }
                .animation(reduceMotion ? nil : RedesignMotion.hover, value: hovering && enabled)
                .animation(reduceMotion ? nil : .easeOut(duration: 0.08), value: configuration.isPressed && enabled)
                .opacity(enabled ? (primary ? (configuration.isPressed ? 0.8 : hovering ? 0.9 : 1) : 1) : (primary ? 0.35 : 0.42))
        }
    }
}

struct RedesignRow: View {
    let symbol: String
    let title: String
    var detail: String = ""
    var detailFontSize: CGFloat = 11
    var busy = false
    var compact = false
    var iconColumnWidth: CGFloat = 22
    var contentSpacing: CGFloat = 12
    var action: () -> Void
    @Environment(\.redesignRowCornerRadius) private var cornerRadius
    @Environment(\.skeinLinkSettingsUI) private var settingsUI

    var body: some View {
        Button(action: action) {
            HStack(spacing: contentSpacing) {
                Image(systemName: symbol)
                    .font(.system(size: 18, weight: .regular))
                    .frame(width: iconColumnWidth, height: 22)
                VStack(alignment: .leading, spacing: 4) {
                    Text(LocalizedStringKey(title)).font(.system(size: 12, weight: .semibold))
                    if !detail.isEmpty {
                        Text(LocalizedStringKey(detail)).font(.system(size: detailFontSize))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                .padding(.leading, settingsUI ? 4 : 0)
                .frame(maxWidth: .infinity, alignment: .leading)
                if busy { ProgressView().controlSize(.small) }
                else {
                    Image(systemName: "chevron.right").font(.system(size: 11))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.45))
                }
            }
            .padding(compact ? 10 : 13)
            .frame(maxWidth: .infinity, minHeight: compact ? 51 : 58, alignment: .leading)
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: cornerRadius))
        .foregroundStyle(SkeinLinkPalette.onSurface)
    }
}

struct RedesignToolRow: View {
    let symbol: String
    let title: String
    var detail: String = ""
    var busy = false
    var cornerRadius: CGFloat = 10
    var action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(spacing: 12) {
                Image(systemName: symbol).font(.system(size: 19))
                    .frame(width: 34, height: 34)
                    .background(SkeinLinkPalette.surfaceFill, in: RoundedRectangle(cornerRadius: 10))
                VStack(alignment: .leading, spacing: 4) {
                    Text(LocalizedStringKey(title)).font(.system(size: 12, weight: .semibold))
                    if !detail.isEmpty {
                        Text(LocalizedStringKey(detail)).font(.system(size: 10))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }.frame(maxWidth: .infinity, alignment: .leading)
                if busy { ProgressView().controlSize(.small) }
                else { Image(systemName: "chevron.right").font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)) }
            }
            .padding(.horizontal, 10).padding(.vertical, 9)
            .frame(maxWidth: .infinity, minHeight: 56, alignment: .leading)
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: cornerRadius))
        .foregroundStyle(SkeinLinkPalette.onSurface)
    }
}

struct RedesignActionButton: View {
    let title: LocalizedStringKey
    var primary = false
    var action: () -> Void

    var body: some View {
        Button(action: action) {
            Text(title).font(.system(size: 12, weight: primary ? .semibold : .regular))
                .frame(maxWidth: .infinity, minHeight: primary ? 41 : 39)
                .foregroundStyle(primary ? SkeinLinkPalette.primaryActionLabel : SkeinLinkPalette.onSurface)
                .background(primary ? SkeinLinkPalette.primaryActionFill : SkeinLinkPalette.surfaceFill,
                            in: RoundedRectangle(cornerRadius: primary ? 11 : 10))
                .overlay {
                    if !primary { RoundedRectangle(cornerRadius: 10).stroke(SkeinLinkPalette.surfaceStroke, lineWidth: 1) }
                }
        }.buttonStyle(RedesignButtonStyle(cornerRadius: primary ? 11 : 10, primary: primary))
    }
}

struct RedesignTextField: View {
    let label: LocalizedStringKey
    let placeholder: LocalizedStringKey
    @Binding var text: String
    var onSubmit: () -> Void
    var onFocusChange: ((Bool) -> Void)? = nil
    @FocusState private var focused: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(label).font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
            TextField(placeholder, text: $text)
                .textFieldStyle(.plain).font(.system(size: 12)).padding(12)
                .skeinLinkRowSurface(cornerRadius: 10)
                .overlay { RoundedRectangle(cornerRadius: 10).stroke(SkeinLinkPalette.selectionInk, lineWidth: focused ? 2 : 0) }
                .focused($focused).accessibilityLabel(Text(label)).onSubmit(onSubmit)
                .onChange(of: focused) { onFocusChange?($0) }
        }.onAppear { focused = true }
    }
}

struct RedesignList<Content: View>: View {
    var cornerRadius: CGFloat = 13
    @ViewBuilder var content: Content

    var body: some View {
        VStack(spacing: 0) { content }
            .environment(\.redesignRowCornerRadius, 0)
            .skeinLinkRowSurface(cornerRadius: cornerRadius)
            .clipShape(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
    }
}

struct RedesignToggleStyle: ToggleStyle {
    var showsLabel = true
    func makeBody(configuration: Configuration) -> some View {
        HStack(spacing: 12) {
            if showsLabel {
                configuration.label
                Spacer(minLength: 0)
            }
            Button { configuration.isOn.toggle() } label: {
                SwitchSurface(isOn: configuration.isOn)
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: 16))
        }
        .accessibilityRepresentation {
            Toggle(isOn: configuration.$isOn) { configuration.label }.toggleStyle(.switch)
        }
    }

    private struct SwitchSurface: View {
        let isOn: Bool
        @Environment(\.colorScheme) private var colorScheme
        @Environment(\.accessibilityReduceMotion) private var reduceMotion

        var body: some View {
            ZStack(alignment: .leading) {
                Capsule().fill(isOn ? SkeinLinkPalette.selectionInk : SkeinLinkPalette.onSurface.opacity(colorScheme == .light ? 0.188235 : 0.145098))
                Circle().fill(isOn ? SkeinLinkPalette.primaryActionLabel : SkeinLinkPalette.onSurface)
                    .frame(width: 14, height: 14)
                    .offset(x: isOn ? 16 : 3)
            }
            .frame(width: 33, height: 20)
            .padding(6)
            .animation(reduceMotion ? nil : .easeOut(duration: 0.18), value: isOn)
        }
    }
}

struct RedesignPanelPage: PreferenceKey {
    static var defaultValue = ""
    static func reduce(value: inout String, nextValue: () -> String) {
        let next = nextValue()
        if !next.isEmpty { value = next }
    }
}

private struct PanelContentHeight: PreferenceKey {
    static var defaultValue: CGFloat = 0
    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) { value = max(value, nextValue()) }
}

private struct PanelHeaderHeight: PreferenceKey {
    static var defaultValue: CGFloat = 0
    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) { value = max(value, nextValue()) }
}

struct RedesignPanel<Content: View>: View {
    let title: String
    var titleLineLimit: Int? = nil
    var focusCloseOnAppear = true
    var onClose: () -> Void
    @ViewBuilder var content: Content
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @FocusState private var closeFocused: Bool
    @State private var contentHeight: CGFloat = 0
    @State private var headerHeight: CGFloat = 63
    @State private var expandedChoice: UUID?
    @State private var choiceViewportHeight: CGFloat?
    @State private var previousPage = ""

    private var viewportContentHeight: CGFloat { choiceViewportHeight ?? contentHeight }

    var body: some View {
        GeometryReader { geometry in
            ZStack(alignment: .bottom) {
                VStack(spacing: 0) {
                    HStack(spacing: 10) {
                        Text(title).font(.system(size: 19, weight: .semibold))
                            .lineLimit(titleLineLimit).truncationMode(.middle)
                            .fixedSize(horizontal: false, vertical: true)
                            .accessibilityAddTraits(.isHeader)
                            .skeinLinkHeadingInset()
                        Spacer(minLength: 0)
                        Button(action: onClose) {
                            Image(systemName: "xmark").font(.system(size: 13))
                                .frame(width: 32, height: 32)
                        }
                        .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                        .accessibilityLabel(Text("Close"))
                        .focused($closeFocused)
                    }
                    .padding(EdgeInsets(top: 18, leading: 18, bottom: 13, trailing: 18))
                    .background {
                        GeometryReader { proxy in Color.clear.preference(key: PanelHeaderHeight.self, value: proxy.size.height) }
                    }
                    ScrollViewReader { scrollProxy in
                        ScrollView {
                            VStack(spacing: 0) {
                                Color.clear.frame(height: 1).id("redesign-panel-top")
                                content
                                    .frame(maxWidth: .infinity, alignment: .leading)
                                    .padding(.horizontal, 18)
                                    .padding(.bottom, 20)
                                    .background {
                                        GeometryReader { proxy in
                                            Color.clear.preference(key: PanelContentHeight.self, value: proxy.size.height)
                                        }
                                    }
                            }
                        }
                        .id(title)
                        .onPreferenceChange(RedesignPanelPage.self) { page in
                            guard !page.isEmpty, previousPage != page else { return }
                            previousPage = page
                            choiceViewportHeight = nil
                            expandedChoice = nil
                            DispatchQueue.main.async {
                                scrollProxy.scrollTo("redesign-panel-top", anchor: .top)
                            }
                        }
                    }
                    .environment(\.expandedRedesignChoice, Binding(
                        get: { expandedChoice },
                        set: { choice in
                            if choice != nil, choiceViewportHeight == nil { choiceViewportHeight = contentHeight }
                            expandedChoice = choice
                        }
                    ))
                    .scrollIndicators(.visible)
                    .frame(height: contentHeight > 0 ? min(viewportContentHeight + 1, max(0, geometry.size.height - 20 - headerHeight)) : nil)
                }
                .frame(maxWidth: .infinity, alignment: .top)
                .frame(height: contentHeight > 0 ? min(headerHeight + viewportContentHeight + 1, geometry.size.height - 20) : nil, alignment: .top)
                .background(SkeinLinkPalette.backdropMiddle)
                .clipShape(RoundedRectangle(cornerRadius: 19, style: .continuous))
                .overlay {
                    RoundedRectangle(cornerRadius: 19, style: .continuous)
                        .stroke(SkeinLinkPalette.surfaceStroke, lineWidth: 1)
                }
                .shadow(color: (colorScheme == .light ? SkeinLinkPalette.onSurface : SkeinLinkPalette.primaryActionLabel).opacity(0.145098), radius: 20, y: -2.5)
                .padding(10)
                .accessibilityAddTraits(.isModal)
                .onAppear { closeFocused = focusCloseOnAppear }
                .onPreferenceChange(PanelHeaderHeight.self) { headerHeight = $0 }
                .onPreferenceChange(PanelContentHeight.self) { contentHeight = $0 }
                .onChange(of: title) { _ in choiceViewportHeight = nil }
                .onExitCommand(perform: handleEscape)
                Button(action: handleEscape) { EmptyView() }
                    .keyboardShortcut(.cancelAction)
                    .frame(width: 0, height: 0)
                    .opacity(0)
                    .accessibilityHidden(true)
            }
            .frame(width: geometry.size.width, height: geometry.size.height, alignment: .bottom)
        }
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .animation(reduceMotion ? nil : RedesignMotion.panel, value: viewportContentHeight)
    }

    private func handleEscape() {
        if expandedChoice != nil { expandedChoice = nil }
        else { onClose() }
    }
}

struct RedesignSearchField: View {
    let title: LocalizedStringKey
    @Binding var query: String
    @FocusState private var focused: Bool

    var body: some View {
        HStack(spacing: 9) {
            Image(systemName: "magnifyingglass").foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
            TextField(title, text: $query).textFieldStyle(.plain).focused($focused)
        }
        .font(.system(size: 12))
        .padding(.horizontal, 12)
        .frame(minHeight: 41)
        .skeinLinkRowSurface(cornerRadius: 11)
        .onAppear { focused = true }
    }
}

struct InlineCalendarInterval: View {
    @Binding var selection: Int
    var enabled: Bool
    @State private var localExpanded = false
    @State private var choiceID = UUID()
    @Environment(\.expandedRedesignChoice) private var panelChoice

    private var expanded: Bool { panelChoice.map { $0.wrappedValue == choiceID } ?? localExpanded }

    private func setExpanded(_ value: Bool) {
        if let panelChoice { panelChoice.wrappedValue = value ? choiceID : nil }
        else { localExpanded = value }
    }
    @FocusState private var focusedMinute: Int?
    @Environment(\.locale) private var locale
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Sync every").font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
            Button {
                withAnimation(reduceMotion ? nil : RedesignMotion.panel) { setExpanded(!expanded) }
            } label: {
                HStack {
                    Text(intervalTitle(selection))
                    Spacer()
                    Image(systemName: "chevron.down")
                }
                .padding(12)
                .skeinLinkRowSurface(cornerRadius: 10)
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
            .disabled(!enabled)
            .accessibilityLabel(Text("Sync every"))
            .accessibilityValue(Text(intervalTitle(selection)))
            .accessibilityIdentifier("calendar-interval")
            .onMoveCommand { direction in
                if direction == .down { setExpanded(true); focusedMinute = CalendarSyncInterval.allowedMinutes.first }
            }
            if expanded && enabled {
                VStack(spacing: 0) {
                    ForEach(CalendarSyncInterval.allowedMinutes, id: \.self) { minutes in
                        Button {
                            selection = minutes
                            setExpanded(false)
                        } label: {
                            HStack {
                                Text(intervalTitle(minutes))
                                Spacer()
                                if selection == minutes { Image(systemName: "checkmark") }
                            }
                            .padding(12)
                        }
                        .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
                        .focused($focusedMinute, equals: minutes)
                        .accessibilityAddTraits(selection == minutes ? .isSelected : [])
                        .onMoveCommand { direction in
                            let values = CalendarSyncInterval.allowedMinutes
                            guard let index = values.firstIndex(of: minutes) else { return }
                            if direction == .down { focusedMinute = values[min(index + 1, values.count - 1)] }
                            if direction == .up { focusedMinute = values[max(index - 1, 0)] }
                        }
                    }
                }
                .skeinLinkRowSurface(cornerRadius: 10)
                .onExitCommand { setExpanded(false) }
            }
        }
        .font(.system(size: 12))
        .onChange(of: enabled) { value in if !value { setExpanded(false) } }
        .animation(reduceMotion ? nil : RedesignMotion.panel, value: expanded)
        .onDisappear { if expanded { setExpanded(false) } }
    }

    private func intervalTitle(_ minutes: Int) -> String {
        if minutes == 1 { return String(localized: "Every minute", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale) }
        if minutes == 60 { return String(localized: "Every hour", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale) }
        return String(localized: "Every \(minutes) minutes", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
    }
}

struct RedesignChoice<Value: Hashable>: View {
    @Binding var selection: Value
    let options: [Value]
    var title: (Value) -> LocalizedStringKey
    @State private var localExpanded = false
    @State private var choiceID = UUID()
    @Environment(\.expandedRedesignChoice) private var panelChoice

    private var expanded: Bool { panelChoice.map { $0.wrappedValue == choiceID } ?? localExpanded }

    private func setExpanded(_ value: Bool) {
        if let panelChoice { panelChoice.wrappedValue = value ? choiceID : nil }
        else { localExpanded = value }
    }
    @FocusState private var focusedOption: Value?
    @Environment(\.isEnabled) private var enabled
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.skeinLinkSettingsUI) private var settingsUI
    @Environment(\.settingsChoiceTitle) private var settingsChoiceTitle

    var body: some View {
        VStack(spacing: 6) {
            Button { setExpanded(!expanded) } label: {
                HStack(spacing: 8) {
                    Text(title(selection)).fixedSize(horizontal: false, vertical: true)
                    Spacer(minLength: 0)
                    Image(systemName: "chevron.down").font(.system(size: 10))
                }
                .font(.system(size: settingsUI ? 13 : 12))
                .padding(10)
                .frame(minHeight: settingsUI ? 42 : 0)
                .skeinLinkRowSurface(cornerRadius: settingsUI ? 11 : 10)
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: settingsUI ? 11 : 10))
            .accessibilityLabel(Text(settingsChoiceTitle ?? title(selection)))
            .accessibilityValue(Text(title(selection)))
            .onMoveCommand { direction in
                if direction == .down { setExpanded(true); focusedOption = options.first }
            }
            if expanded && enabled {
                RedesignList {
                    ForEach(options, id: \.self) { option in
                        Button { selection = option; setExpanded(false) } label: {
                            HStack(spacing: 8) {
                                Text(title(option)).fixedSize(horizontal: false, vertical: true)
                                Spacer(minLength: 0)
                                if option == selection { Image(systemName: "checkmark") }
                            }
                            .font(.system(size: settingsUI ? 13 : 12)).padding(10)
                            .frame(minHeight: settingsUI ? 42 : 0)
                        }
                        .buttonStyle(RedesignButtonStyle(cornerRadius: settingsUI ? 8 : 10))
                        .focused($focusedOption, equals: option)
                        .accessibilityAddTraits(option == selection ? .isSelected : [])
                        .onMoveCommand { direction in
                            guard let i = options.firstIndex(of: option) else { return }
                            if direction == .down { focusedOption = options[min(i + 1, options.count - 1)] }
                            if direction == .up { focusedOption = options[max(i - 1, 0)] }
                        }
                    }
                }
                .onExitCommand { setExpanded(false) }
            }
        }
        .onChange(of: enabled) { value in if !value { setExpanded(false) } }
        .animation(reduceMotion ? nil : RedesignMotion.panel, value: expanded)
        .onDisappear { if expanded { setExpanded(false) } }
    }
}

extension View {
    func skeinLinkHeadingInset() -> some View { padding(.leading, 4) }
}

struct RedesignPageHeader<Accessory: View>: View {
    let title: LocalizedStringKey
    @ViewBuilder var accessory: Accessory

    var body: some View {
        HStack(spacing: 15) {
            Text(title).font(.system(size: 23, weight: .semibold))
                .accessibilityAddTraits(.isHeader)
                .skeinLinkHeadingInset()
            Spacer(minLength: 0)
            accessory
        }
        .frame(minHeight: 38)
        .padding(.top, 10).padding(.bottom, 18)
    }
}

struct RedesignPageDescription: View {
    let text: LocalizedStringKey

    var body: some View {
        Text(text).font(.system(size: 11))
            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
            .lineSpacing(4).fixedSize(horizontal: false, vertical: true)
            .skeinLinkHeadingInset().padding(.bottom, 18)
    }
}
