import SwiftUI

private struct GlassSurfaceModifier: ViewModifier {
    var cornerRadius: CGFloat
    @Environment(\.skeinLinkRedesignUI) private var redesignUI
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency

    func body(content: Content) -> some View {
        if redesignUI && reduceTransparency {
            content.background(SkeinLinkPalette.backdropMiddle, in: RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
        } else if #available(macOS 26.0, *) {
            content.glassEffect(.regular, in: RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
        } else {
            content
                .background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
        }
    }
}

private struct SkeinLinkWindowBackdrop: View {
    var body: some View {
        ZStack {
            LinearGradient(
                colors: [
                    SkeinLinkPalette.backdropTop,
                    SkeinLinkPalette.backdropMiddle,
                    SkeinLinkPalette.backdropBottom,
                ],
                startPoint: .topLeading,
                endPoint: .bottomTrailing
            )

            RadialGradient(
                colors: [SkeinLinkPalette.backdropGlowStart, .clear],
                center: .topTrailing,
                startRadius: 0,
                endRadius: 520
            )

            RadialGradient(
                colors: [SkeinLinkPalette.backdropGlowEnd, .clear],
                center: .bottom,
                startRadius: 0,
                endRadius: 580
            )
        }
    }
}

private struct WindowGlassSurfaceModifier: ViewModifier {
    var enabled: Bool

    @ViewBuilder
    func body(content: Content) -> some View {
        if !enabled {
            content
        } else {
            ZStack {
                SkeinLinkWindowBackdrop()
                    .ignoresSafeArea()
                content
            }
        }
    }
}

private struct RowSurfaceModifier: ViewModifier {
    var cornerRadius: CGFloat

    func body(content: Content) -> some View {
        let shape = RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
        return content
            .background(SkeinLinkPalette.surfaceFill, in: shape)
            .overlay(shape.stroke(SkeinLinkPalette.surfaceStroke, lineWidth: 1))
    }
}

extension View {
    func skeinLinkRowSurface(cornerRadius: CGFloat = 14) -> some View {
        modifier(RowSurfaceModifier(cornerRadius: cornerRadius))
    }

    func skeinLinkGlassSurface(cornerRadius: CGFloat = 20) -> some View {
        modifier(GlassSurfaceModifier(cornerRadius: cornerRadius))
    }

    func skeinLinkWindowGlassSurface(enabled: Bool = true) -> some View {
        modifier(WindowGlassSurfaceModifier(enabled: enabled))
    }
}

struct GlassSurfaceGroup<Content: View>: View {
    var spacing: CGFloat = 8
    @ViewBuilder var content: Content

    var body: some View {
        if #available(macOS 26.0, *) {
            GlassEffectContainer(spacing: spacing) { content }
        } else {
            content
        }
    }
}

struct SkeinLinkRowButtonStyle: ButtonStyle {
    var cornerRadius: CGFloat = 12
    var inset: CGFloat = 0
    var roominess = EdgeInsets()
    var fillsWidth = false

    func makeBody(configuration: Configuration) -> some View {
        Content(
            configuration: configuration,
            cornerRadius: cornerRadius,
            inset: inset,
            roominess: roominess,
            fillsWidth: fillsWidth
        )
    }

    private struct Content: View {
        let configuration: ButtonStyleConfiguration
        let cornerRadius: CGFloat
        let inset: CGFloat
        let roominess: EdgeInsets
        let fillsWidth: Bool
        @State private var hovering = false
        @Environment(\.isEnabled) private var isEnabled
        @Environment(\.accessibilityReduceMotion) private var reduceMotion
        @Environment(\.skeinLinkRedesignUI) private var redesignUI

        var body: some View {
            let shape = RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
            let highlight = isEnabled ? (configuration.isPressed ? 0.12 : (hovering ? 0.06 : 0)) : 0
            return configuration.label
                .padding(roominess)
                .frame(maxWidth: fillsWidth ? .infinity : nil)
                .overlay(
                    shape
                        .fill(SkeinLinkPalette.onSurface.opacity(highlight))
                        .padding(.horizontal, inset)
                        .allowsHitTesting(false)
                )
                .contentShape(shape)
                .onHover { hovering = $0 }
                .animation(reduceMotion ? nil : (redesignUI ? RedesignMotion.hover : .easeOut(duration: 0.12)), value: hovering && isEnabled)
                .animation(reduceMotion ? nil : .easeOut(duration: 0.08), value: configuration.isPressed && isEnabled)
        }
    }
}

struct SkeinLinkTileButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        Content(configuration: configuration)
    }

    private struct Content: View {
        let configuration: ButtonStyleConfiguration
        @State private var hovering = false
        @Environment(\.isEnabled) private var isEnabled
        @Environment(\.accessibilityReduceMotion) private var reduceMotion
        @Environment(\.skeinLinkRedesignUI) private var redesignUI

        var body: some View {
            configuration.label
                .scaleEffect(isEnabled && !reduceMotion && !redesignUI ? (configuration.isPressed ? 0.985 : (hovering ? 1.008 : 1)) : 1)
                .brightness(isEnabled && hovering && !configuration.isPressed && !redesignUI ? 0.03 : 0)
                .overlay {
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .fill(SkeinLinkPalette.onSurface.opacity(redesignUI && isEnabled ? (configuration.isPressed ? 0.12 : hovering ? 0.06 : 0) : 0))
                        .allowsHitTesting(false)
                }
                .onHover { hovering = $0 }
                .animation(reduceMotion ? nil : (redesignUI ? RedesignMotion.hover : .easeOut(duration: 0.14)), value: hovering && isEnabled)
                .animation(reduceMotion ? nil : .easeOut(duration: 0.09), value: configuration.isPressed && isEnabled)
        }
    }
}
