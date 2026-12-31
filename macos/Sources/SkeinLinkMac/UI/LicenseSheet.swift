import SwiftUI

struct LicenseSheet: View {
    @Environment(\.dismiss) private var dismiss
    @State private var selected = "NOTICE"
    private let folder = Bundle.main.bundleURL.appendingPathComponent("Contents/Resources/Licenses")

    private var documents: [String] {
        let names = (try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? []
        return ["NOTICE", "LICENSE"] + names.filter { $0.hasSuffix(".txt") }.sorted()
    }

    var body: some View {
        VStack(spacing: 14) {
            HStack {
                Text("Licenses").font(.headline)
                Spacer()
                Link("Source code", destination: URL(string: "https://github.com/Freed3310/skein-link-releases")!)
                Button("Close") { dismiss() }.keyboardShortcut(.cancelAction)
            }
            Picker("Licenses", selection: $selected) {
                ForEach(documents, id: \.self) { name in Text(verbatim: name).tag(name) }
            }.labelsHidden().frame(maxWidth: .infinity, alignment: .leading)
            ScrollView {
                if let text = try? String(contentsOf: folder.appendingPathComponent(selected), encoding: .utf8) {
                    Text(verbatim: text).textSelection(.enabled).frame(maxWidth: .infinity, alignment: .leading)
                } else {
                    Text("Could not open the license text.")
                }
            }.id(selected)
        }
        .padding(22)
        .frame(width: 590, height: 440)
    }
}
