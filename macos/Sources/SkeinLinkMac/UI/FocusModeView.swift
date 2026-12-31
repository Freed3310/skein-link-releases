import SwiftUI

struct CompactFocusControl: View {
    @ObservedObject var store: FocusModeStore
    var onDuration: () -> Void
    var durationFocus: FocusState<HomePanel?>.Binding

    var body: some View {
        HStack(spacing: 0) {
            Button {
                if store.isActive { store.stop() } else { store.start() }
            } label: {
                HStack(spacing: 9) {
                    Image(systemName: "moon").font(.system(size: 19))
                    VStack(alignment: .leading, spacing: 3) {
                        HStack(spacing: 5) {
                            Text("Focus").font(.system(size: 12, weight: .semibold))
                            if store.isActive, store.expiresAt != nil {
                                Text(store.remainingText).font(.system(size: 10)).monospacedDigit()
                            }
                        }
                        if store.isActive { Text("Click to turn off").font(.system(size: 9)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)) }
                    }
                    Spacer(minLength: 0)
                }
                .padding(.horizontal, 13)
                .frame(maxWidth: .infinity, minHeight: 47)
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: 0))
            .accessibilityLabel(Text(store.isActive ? "Turn Focus off" : "Turn Focus on"))
            .accessibilityIdentifier("focus-toggle")
            Divider().opacity(0.3)
            Button(action: onDuration) {
                Image(systemName: "chevron.down").font(.system(size: 10))
                    .frame(width: 34, height: 47)
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: 0))
            .accessibilityLabel(Text("Focus duration"))
            .accessibilityIdentifier("focus-duration")
            .focused(durationFocus, equals: .focus)
        }
        .frame(height: 47)
        .background(SkeinLinkPalette.brandInk.opacity(store.isActive ? 0.08 : 0))
        .overlay { RoundedRectangle(cornerRadius: 13).stroke(SkeinLinkPalette.brandInk, lineWidth: store.isActive ? 1 : 0) }
        .skeinLinkRowSurface(cornerRadius: 13)
        .clipShape(RoundedRectangle(cornerRadius: 13, style: .continuous))
    }
}

struct FocusDurationPanel: View {
    @ObservedObject var store: FocusModeStore
    var onClose: () -> Void
    @State private var chosen: FocusDuration
    @FocusState private var focusedDuration: FocusDuration?
    @Environment(\.locale) private var locale

    init(store: FocusModeStore, onClose: @escaping () -> Void) {
        self.store = store
        self.onClose = onClose
        _chosen = State(initialValue: store.selectedDuration)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("Pause showing notifications, codes and clipboard sync. Files and calendar will keep working.")
                .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .lineSpacing(5)
                .fixedSize(horizontal: false, vertical: true).skeinLinkHeadingInset()
            VStack(spacing: 8) {
                LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 8), count: 4), spacing: 8) {
                    ForEach(FocusDuration.allCases.filter { $0.minutes != nil }, id: \.self) { duration in
                        durationButton(duration)
                    }
                }
                durationButton(.untilTurnedOff)
            }
            VStack(alignment: .leading, spacing: 4) {
                if store.isActive {
                    Text(store.expiresAt == nil ? String(localized: "Until turned off") : store.remainingText)
                        .font(.system(size: 11, weight: .semibold)).monospacedDigit()
                }
                Text(store.isActive ? "After turning off Focus we will restore your previous settings." : "After Focus we will restore your previous settings. Nothing needs to change on your Android.")
            }
                .font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .lineSpacing(5)
                .fixedSize(horizontal: false, vertical: true)
                .padding(13).frame(maxWidth: .infinity, alignment: .leading)
                .skeinLinkRowSurface(cornerRadius: 12)
            Button {
                store.start(chosen)
                onClose()
            } label: {
                Text(store.isActive ? "Change duration" : "Turn Focus on")
                    .font(.system(size: 12, weight: .semibold))
                    .frame(maxWidth: .infinity, minHeight: 41)
                    .background(SkeinLinkPalette.primaryActionFill, in: RoundedRectangle(cornerRadius: 11))
                    .foregroundStyle(SkeinLinkPalette.primaryActionLabel)
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: 11, primary: true))
            if store.isActive {
                Button {
                    store.stop()
                    onClose()
                } label: {
                    Text("Turn Focus off").frame(maxWidth: .infinity, minHeight: 39)
                        .skeinLinkRowSurface(cornerRadius: 10)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
            }
        }.onAppear { focusedDuration = .fifteenMinutes }
    }

    private func durationButton(_ duration: FocusDuration) -> some View {
        Button { chosen = duration } label: {
            Text(duration.minutes.map { String(localized: "\($0) min", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale) } ?? String(localized: "Until turned off", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale))
                .font(.system(size: 12))
                .fixedSize(horizontal: false, vertical: true)
                .frame(maxWidth: .infinity, minHeight: 44)
                .background(SkeinLinkBrand.gradientEnd.opacity(chosen == duration ? 0.11 : 0))
                .skeinLinkRowSurface(cornerRadius: 10)
                .overlay {
                    RoundedRectangle(cornerRadius: 10)
                        .stroke(SkeinLinkBrand.gradientEnd.opacity(chosen == duration ? 0.55 : 0), lineWidth: 1)
                }
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
        .accessibilityAddTraits(chosen == duration ? .isSelected : [])
        .accessibilityIdentifier("focus-" + duration.rawValue)
        .focused($focusedDuration, equals: duration)
    }
}

struct FocusModeRow: View {
    @ObservedObject var store: FocusModeStore
    @State private var expanded = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 0) {
                Button {
                    if store.isActive { store.stop() } else { store.start() }
                } label: {
                    HStack(spacing: 12) {
                        Image(systemName: "moon.fill")
                            .font(.system(size: 15, weight: .medium))
                            .foregroundStyle(SkeinLinkPalette.onSurface)
                            .frame(width: 38, height: 38)
                            .background(SkeinLinkPalette.onSurface.opacity(0.09), in: RoundedRectangle(cornerRadius: 10))
                        VStack(alignment: .leading, spacing: 3) {
                            HStack(spacing: 6) {
                                Text("Focus").font(.system(size: 13.5, weight: .semibold))
                                if store.isActive, store.expiresAt != nil {
                                    Text(store.remainingText).monospacedDigit()
                                        .foregroundStyle(SkeinLinkPalette.brandInk)
                                }
                            }
                            Text(store.isActive ? "Notifications, codes and clipboard are paused" : "Pause notifications, codes and clipboard")
                                .font(.system(size: 10.5))
                                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.56))
                                .fixedSize(horizontal: false, vertical: true)
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)
                    }
                    .padding(.leading, 14)
                    .padding(.trailing, 6)
                    .frame(maxWidth: .infinity, minHeight: 66)
                    .contentShape(Rectangle())
                }
                .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 0, fillsWidth: true))
                .accessibilityLabel(Text(store.isActive ? "Turn Focus off" : "Turn Focus on"))
                .accessibilityIdentifier("focus-toggle")
                Button {
                    withAnimation(.easeInOut(duration: 0.2)) { expanded.toggle() }
                } label: {
                    Image(systemName: "chevron.down")
                        .font(.system(size: 11, weight: .bold))
                        .rotationEffect(.degrees(expanded ? 180 : 0))
                        .frame(width: 38, height: 44)
                        .contentShape(Rectangle())
                }
                .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 14))
                .padding(.trailing, 6)
                .accessibilityLabel(Text("Focus duration"))
                .accessibilityValue(Text(expanded ? "Expanded" : "Collapsed"))
                .accessibilityIdentifier("focus-duration")
            }
            .background(SkeinLinkPalette.brandInk.opacity(store.isActive ? 0.06 : 0))
            if expanded {
                VStack(spacing: 6) {
                    Divider().opacity(0.2)
                    LazyVGrid(columns: [GridItem(.flexible()), GridItem(.flexible())], spacing: 6) {
                        ForEach(FocusDuration.allCases.filter { $0.minutes != nil }, id: \.self) { duration in
                            durationButton(duration)
                        }
                    }
                    durationButton(.untilTurnedOff)
                    Button {
                        store.stop()
                        expanded = false
                    } label: {
                        Text("Turn Focus off").frame(maxWidth: .infinity, minHeight: 32)
                    }
                    .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 12, fillsWidth: true))
                    .disabled(!store.isActive)
                    .opacity(store.isActive ? 1 : 0.5)
                    .accessibilityIdentifier("focus-off")
                }
                .padding(.horizontal, 14)
                .padding(.bottom, 12)
                .transition(reduceMotion ? .opacity : .opacity.combined(with: .move(edge: .top)))
            }
        }
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .animation(.easeInOut(duration: 0.2), value: expanded)
        .animation(.easeInOut(duration: 0.2), value: store.isActive)
    }

    private func durationButton(_ duration: FocusDuration) -> some View {
        Button {
            store.start(duration)
            expanded = false
        } label: {
            HStack(spacing: 6) {
                Text(LocalizedStringKey(duration.titleKey))
                Spacer(minLength: 0)
                if store.isActive, store.selectedDuration == duration { Image(systemName: "checkmark") }
            }
            .font(.system(size: 12, weight: .medium))
            .padding(.horizontal, 10)
            .frame(maxWidth: .infinity, minHeight: 32)
            .background(SkeinLinkPalette.brandInk.opacity(0.07), in: RoundedRectangle(cornerRadius: 12))
        }
        .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 12, fillsWidth: true))
        .accessibilityIdentifier("focus-" + duration.rawValue)
    }
}

struct FocusModeIndicator: View {
    @ObservedObject var store: FocusModeStore
    @Environment(\.locale) private var locale

    var body: some View {
        if store.isActive {
            HStack(spacing: 8) {
                Image(systemName: "moon.fill")
                    .foregroundStyle(SkeinLinkPalette.onSurface)
                Text("Focus").fontWeight(.semibold)
                Text(store.expiresAt == nil ? String(localized: "Without a timer", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale) : store.remainingText)
                    .monospacedDigit()
                Spacer(minLength: 4)
                Button("Turn off", action: store.stop)
                    .buttonStyle(SkeinLinkRowButtonStyle(
                        cornerRadius: 12,
                        roominess: EdgeInsets(top: 5, leading: 8, bottom: 5, trailing: 8)
                    ))
                    .accessibilityLabel(Text("Turn Focus off"))
            }
            .font(.system(size: 11))
            .foregroundStyle(SkeinLinkPalette.brandInk)
            .padding(.horizontal, 12)
            .frame(minHeight: 36)
            .background(SkeinLinkPalette.brandInk.opacity(0.12), in: RoundedRectangle(cornerRadius: 14))
            .padding(.horizontal, 18)
            .padding(.vertical, 5)
            .accessibilityIdentifier("focus-indicator")
            .transition(.opacity)
        }
    }
}
