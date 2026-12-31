import AppKit
import SwiftUI

struct PairingPresentationView: View {
    enum Stage {
        case qr(NSImage)
        case confirmation(String)
        case awaitingActivation
        case success(String)
    }

    let stage: Stage
    var onReject: () -> Void = {}
    var onConfirm: () -> Void = {}
    var onContinue: () -> Void = {}
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var appeared = false

    var body: some View {
        GeometryReader { geometry in
            VStack(spacing: 0) {
                HStack(spacing: 10) {
                    BrandMark(size: 28)
                    Text("Skein Link").font(.system(size: 14, weight: .semibold))
                    Spacer(minLength: 0)
                }
                .padding(.horizontal, 22).frame(height: 55)
                ScrollView {
                    VStack(spacing: 24) {
                        switch stage {
                        case .qr(let image): qrContent(image)
                        case .confirmation(let code): confirmationContent(code)
                        case .awaitingActivation: awaitingActivationContent
                        case .success(let name): successContent(name)
                        }
                    }
                    .frame(maxWidth: 440)
                    .frame(maxWidth: .infinity, minHeight: max(0, geometry.size.height - 103))
                    .padding(24)
                }
                .scrollIndicators(.hidden)
            }
        }
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .environment(\.skeinLinkRedesignUI, true)
        .onAppear { withAnimation(reduceMotion ? nil : RedesignMotion.panel) { appeared = true } }
    }

    private func qrContent(_ image: NSImage) -> some View {
        VStack(spacing: 24) {
            copy(title: "Pair a new device", detail: "Open Skein Link on your Android and scan this code")
            Image(nsImage: image)
                .resizable().interpolation(.none).scaledToFit()
                .frame(maxWidth: 224, maxHeight: 224)
                .padding(14)
                .background(.white, in: RoundedRectangle(cornerRadius: 18, style: .continuous))
                .accessibilityLabel(Text("Pair a new device"))
        }
    }

    private func confirmationContent(_ code: String) -> some View {
        VStack(spacing: 24) {
            Image(systemName: "iphone").font(.system(size: 42, weight: .regular))
            copy(title: "Android", detail: "Compare this code with the one shown on your Android")
            HStack(spacing: 8) {
                ForEach(Array(code.enumerated()), id: \.offset) { _, character in
                    Text(String(character))
                        .font(.system(size: 24, weight: .semibold, design: .monospaced))
                        .frame(maxWidth: .infinity, minHeight: 54)
                        .skeinLinkRowSurface(cornerRadius: 12)
                }
            }
            HStack(spacing: 12) {
                action("Doesn't match", primary: false, role: .destructive, onReject)
                action("Codes match", primary: true, onConfirm)
            }
        }
    }

    private func successContent(_ name: String) -> some View {
        VStack(spacing: 24) {
            ZStack {
                Circle().fill(SkeinLinkBrand.gradientStart.opacity(0.12))
                Circle().stroke(SkeinLinkBrand.gradient, lineWidth: 1.5)
                Image(systemName: "checkmark")
                    .font(.system(size: 36, weight: .medium)).foregroundStyle(SkeinLinkBrand.gradient)
            }
            .frame(width: 94, height: 94)
            .scaleEffect(appeared || reduceMotion ? 1 : 0.9)
            VStack(spacing: 9) {
                Text("Connected to \(name)").font(.system(size: 23, weight: .semibold))
                Text("Clipboard sync and notifications are ready to use")
                    .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
            }
            .multilineTextAlignment(.center).fixedSize(horizontal: false, vertical: true)
            action("Done", primary: true, onContinue)
        }
    }

    private var awaitingActivationContent: some View {
        VStack(spacing: 24) {
            Image(systemName: "link").font(.system(size: 42, weight: .regular))
            copy(title: "Waiting for activation", detail: "Finish pairing in Skein Link on Android.")
            action("Cancel Pairing", primary: false, onReject)
        }
    }

    private func copy(title: LocalizedStringKey, detail: LocalizedStringKey) -> some View {
        VStack(spacing: 9) {
            Text(title).font(.system(size: 23, weight: .semibold)).accessibilityAddTraits(.isHeader)
            Text(detail).font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .lineSpacing(3)
        }
        .multilineTextAlignment(.center).fixedSize(horizontal: false, vertical: true)
    }

    private func action(_ title: LocalizedStringKey, primary: Bool, role: ButtonRole? = nil,
                        _ callback: @escaping () -> Void) -> some View {
        Button(role: role, action: callback) {
            Text(title).font(.system(size: 13, weight: .semibold))
                .multilineTextAlignment(.center).fixedSize(horizontal: false, vertical: true)
                .frame(maxWidth: .infinity, minHeight: 46)
                .padding(.horizontal, 12)
                .background(primary ? SkeinLinkPalette.primaryActionFill : SkeinLinkPalette.surfaceFill,
                            in: RoundedRectangle(cornerRadius: 14, style: .continuous))
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 14, primary: primary))
        .foregroundStyle(primary ? SkeinLinkPalette.primaryActionLabel : SkeinLinkPalette.onSurface)
    }
}
