import AppKit
import SwiftUI

struct DesktopTextField: View {
    let title: LocalizedStringKey
    @Binding var text: String
    var symbol: String? = nil
    var prompt: LocalizedStringKey? = nil
    var onFocusChange: ((Bool) -> Void)? = nil
    @FocusState private var focused: Bool

    var body: some View {
        HStack(spacing: 8) {
            if let symbol {
                Image(systemName: symbol)
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
            }
            TextField(title, text: $text, prompt: prompt.map { Text($0) })
                .textFieldStyle(.plain)
                .focused($focused)
                .onChange(of: focused) { onFocusChange?($0) }
        }
        .font(.system(size: 12))
        .padding(.horizontal, 12)
        .frame(height: 42)
        .skeinLinkRowSurface(cornerRadius: 11)
        .overlay {
            RoundedRectangle(cornerRadius: 11, style: .continuous).inset(by: 1)
                .stroke(SkeinLinkPalette.selectionInk, lineWidth: 2)
                .opacity(focused ? 1 : 0).allowsHitTesting(false)
        }
    }
}

struct DesktopRowHover: ViewModifier {
    var cornerRadius: CGFloat = 10
    var selected = false
    @State private var hovering = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    func body(content: Content) -> some View {
        content
            .background(SkeinLinkPalette.onSurface.opacity(selected ? (hovering ? 0.105 : 0.08) : hovering ? 0.06 : 0),
                        in: RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
            .onHover { hovering = $0 }
            .animation(reduceMotion ? nil : RedesignMotion.hover, value: hovering)
    }
}

struct DesktopNativeListStyle: NSViewRepresentable {
    func makeNSView(context: Context) -> SelectionStyleView { SelectionStyleView() }
    func updateNSView(_ view: SelectionStyleView, context: Context) { view.applyStyle() }

    final class SelectionStyleView: NSView {
        override func hitTest(_ point: NSPoint) -> NSView? { nil }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            applyStyle()
        }

        override func viewDidMoveToSuperview() {
            super.viewDidMoveToSuperview()
            applyStyle()
        }

        func applyStyle() {
            var ancestor = superview
            while let view = ancestor {
                if let table = view as? NSTableView {
                    table.selectionHighlightStyle = .none
                    return
                }
                ancestor = view.superview
            }
        }
    }
}
