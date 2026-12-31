import SwiftUI
import PhoneNumberKit

enum PhoneNumberInput {
    static let placeholder: LocalizedStringKey = "+7 …"
    private static let partial = PartialFormatter()

    fileprivate static func format(_ value: String) -> String {
        let number = value.hasPrefix("++") ? "+" + value.drop(while: { $0 == "+" }) : value
        return partial.formatPartial(number)
    }

    static func formatForDisplay(_ value: String) -> String {
        let formatted = format(value)
        let isSignificant: (Character) -> Bool = { !$0.isWhitespace && !"().-".contains($0) }
        return formatted.filter(isSignificant) == value.filter(isSignificant) ? formatted : value
    }

    static func focusChanged(_ focused: Bool, text: Binding<String>) {
        if focused && text.wrappedValue.isEmpty {
            text.wrappedValue = "+"
        } else if !focused && text.wrappedValue == "+" {
            text.wrappedValue = ""
        }
    }

    static func hasNumber(_ value: String) -> Bool {
        let text = value.trimmingCharacters(in: .whitespacesAndNewlines)
        return !text.isEmpty && text != "+"
    }
}

extension View {
    func phoneNumberMask(_ text: Binding<String>) -> some View {
        onChange(of: text.wrappedValue) { value in
            let formatted = PhoneNumberInput.format(value)
            if formatted != value { text.wrappedValue = formatted }
        }
    }
}

struct ContactDraft: Identifiable {
    var id: String { contactId.isEmpty ? "new" : contactId }
    var contactId: String = ""
    var displayName: String = ""
    var phones: [PhoneDraft] = [PhoneDraft()]

    var isNew: Bool { contactId.isEmpty }

    var cleanedPhones: [ContactPhone] {
        phones
            .filter { PhoneNumberInput.hasNumber($0.number) }
            .map { ContactPhone(label: $0.label.isEmpty ? "mobile" : $0.label, number: $0.number) }
    }

    var canSave: Bool {
        !displayName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && !cleanedPhones.isEmpty
    }

    static func editing(_ contact: ContactInfo) -> ContactDraft {
        ContactDraft(
            contactId: contact.contactId,
            displayName: contact.displayName,
            phones: contact.phones.isEmpty
                ? [PhoneDraft()]
                : contact.phones.map { PhoneDraft(label: $0.label, number: $0.number) }
        )
    }
}

struct PhoneDraft: Identifiable {
    let id = UUID()
    var label: String = "mobile"
    var number: String = ""
}

struct ContactEditorView: View {
    @Binding var draft: ContactDraft
    var onCancel: () -> Void
    var onSave: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text(draft.isNew ? LocalizedStringKey("New contact") : LocalizedStringKey("Edit contact"))
                .font(.system(size: 19, weight: .semibold)).skeinLinkHeadingInset()

            field("Name", text: $draft.displayName)

            VStack(alignment: .leading, spacing: 8) {
                Text("Numbers").font(.system(size: 12, weight: .semibold)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
                ForEach($draft.phones) { $phone in
                    HStack(spacing: 8) {
                        field("Label", text: $phone.label).frame(width: 110)
                        phoneField("Number", text: $phone.number)
                        Button {
                            draft.phones.removeAll { $0.id == phone.id }
                            if draft.phones.isEmpty { draft.phones = [PhoneDraft()] }
                        } label: {
                            Image(systemName: "minus.circle.fill")
                                .foregroundStyle(SkeinLinkPalette.dangerInk)
                                .frame(width: 34, height: 34)
                                .contentShape(Rectangle())
                        }
                        .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                        .help("Remove number")
                    }
                }
                SettingsActionButton(title: "Add number") { draft.phones.append(PhoneDraft()) }
            }

            HStack {
                Spacer()
                SettingsActionButton(title: "Cancel", action: onCancel)
                RedesignActionButton(title: "Save", primary: true, action: onSave)
                    .frame(width: 104)
                    .disabled(!draft.canSave)
            }
            Text("Saved on Android")
                .font(.caption2)
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
        }
        .padding(22)
        .frame(width: 420)
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .skeinLinkWindowGlassSurface()
    }

    private func field(_ title: LocalizedStringKey, text: Binding<String>) -> some View {
        DesktopTextField(title: title, text: text)
    }

    private func phoneField(_ title: LocalizedStringKey, text: Binding<String>) -> some View {
        DesktopTextField(title: title, text: text, prompt: PhoneNumberInput.placeholder) { focused in
            PhoneNumberInput.focusChanged(focused, text: text)
        }
        .phoneNumberMask(text)
    }
}

struct ContactEditorSheet: View {
    @State private var draft: ContactDraft
    var onCancel: () -> Void
    var onSave: (ContactDraft) -> Void

    init(
        initialDraft: ContactDraft,
        onCancel: @escaping () -> Void,
        onSave: @escaping (ContactDraft) -> Void
    ) {
        _draft = State(initialValue: initialDraft)
        self.onCancel = onCancel
        self.onSave = onSave
    }

    var body: some View {
        ContactEditorView(
            draft: $draft,
            onCancel: onCancel,
            onSave: { onSave(draft) }
        )
    }
}

struct NewMessageView: View {
    let contacts: [ContactInfo]
    @Binding var address: String
    var onCancel: () -> Void
    var onStart: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("New message").font(.system(size: 19, weight: .semibold)).skeinLinkHeadingInset()
            DesktopTextField(title: "Number", text: $address)
                .phoneNumberMask($address)

            if !contacts.isEmpty {
                Text("Or pick a contact").font(.system(size: 12, weight: .semibold)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 2) {
                        ForEach(contacts) { contact in
                            ForEach(contact.phones) { phone in
                                Button { address = phone.number } label: {
                                    HStack(spacing: 8) {
                                        Text(contact.displayName).font(.system(size: 12, weight: .semibold))
                                        Text(phone.number).font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                                        Spacer()
                                    }
                                    .padding(.horizontal, 10)
                                    .frame(minHeight: 44)
                                    .contentShape(Rectangle())
                                }
                                .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
                                .background(
                                    RoundedRectangle(cornerRadius: 10)
                                        .fill(address == phone.number ? SkeinLinkPalette.onSurface.opacity(0.08) : .clear)
                                )
                            }
                        }
                    }
                }
                .frame(height: 190)
            }

            HStack {
                Spacer()
                SettingsActionButton(title: "Cancel", action: onCancel)
                RedesignActionButton(title: "Start", primary: true, action: onStart)
                    .frame(width: 104)
                    .disabled(address.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
        }
        .padding(22)
        .frame(width: 420)
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .skeinLinkWindowGlassSurface()
    }
}
