import AppKit
import SwiftUI
@testable import HisingenSupport

/// Measurements every Settings surface shares.
@MainActor
enum SettingsMetrics {
    /// A label and its control stay within one glance of each other however wide the window is.
    static let columnWidth: CGFloat = 700
    /// Below this much room, measured in text, the sidebar gives way to the section bar.
    static let sidebarBreakpoint: CGFloat = 680
    /// Below this much room a row stacks its control under the label.
    static let stackedRowBreakpoint: CGFloat = 400
    static let rowPadding: CGFloat = 9
    static let dependentInset: CGFloat = 18

    static func showsSidebar(width: CGFloat, textScale: CGFloat) -> Bool {
        width / max(textScale, 0.1) >= sidebarBreakpoint
    }

    static func stacksRows(contentWidth: CGFloat, textScale: CGFloat) -> Bool {
        contentWidth / max(textScale, 0.1) < stackedRowBreakpoint
    }
}

extension EnvironmentValues {
    /// True when the content column is too narrow for a label and its control side by side.
    @Entry var settingsStacksRows = false
    /// The heading at the top of the page, so a card with the same name does not repeat it.
    @Entry var settingsPageTitle: String?
}

/// The one row Settings is built from: what the setting is, what it does, and its control on the
/// trailing edge, over a hairline. It is also the search target for its own title.
@MainActor
struct SettingsRow<Control: View>: View {
    let title: String
    var detail: String?
    var badge: String?
    /// Explains the setting at more length than a detail line should.
    var info: String?
    /// A row that only matters while the row above it is on sits one step in.
    var isDependent = false
    var isAvailable = true
    @ViewBuilder var control: Control

    @Environment(\.settingsStacksRows) private var stacks

    init(_ title: String, detail: String? = nil, badge: String? = nil, info: String? = nil,
         isDependent: Bool = false, isAvailable: Bool = true, @ViewBuilder control: () -> Control) {
        self.title = title
        self.detail = detail
        self.badge = badge
        self.info = info
        self.isDependent = isDependent
        self.isAvailable = isAvailable
        self.control = control()
    }

    var body: some View {
        let layout = stacks
            ? AnyLayout(VStackLayout(alignment: .leading, spacing: 8))
            : AnyLayout(HStackLayout(alignment: .center, spacing: 16))
        layout {
            text
                .frame(maxWidth: .infinity, alignment: .leading)
            control
                .frame(maxWidth: stacks ? .infinity : nil, alignment: stacks ? .leading : .trailing)
                .layoutPriority(1)
        }
        .padding(.leading, isDependent ? SettingsMetrics.dependentInset : 0)
        .padding(.vertical, SettingsMetrics.rowPadding)
        .frame(minHeight: 42)
        .overlay(alignment: .bottom) { PanelRule() }
        .settingsMatch(title)
    }

    private var text: some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack(spacing: 6) {
                Text(title)
                    .hisType(.body)
                    .foregroundStyle(isAvailable ? HisingenTheme.ink : HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
                if let badge { SettingsBadge(badge) }
                if let info {
                    // Laid out as tall as the text, so a row with an explanation is no taller than
                    // its neighbours. The button keeps its full 24 points to press.
                    InformationButton(message: info, subject: title).frame(height: 14)
                }
            }
            if let detail {
                Text(detail)
                    .hisType(.label)
                    .hisCaptionLeading()
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}

/// A switch whose whole row answers the pointer, not only the small control at its end.
@MainActor
struct SettingsToggleRow<Accessory: View>: View {
    let title: String
    var detail: String?
    var badge: String?
    var info: String?
    var isDependent = false
    var isAvailable = true
    @Binding var isOn: Bool
    @ViewBuilder var accessory: Accessory

    @State private var hovered = false
    @Environment(\.isEnabled) private var isEnabled

    init(_ title: String, detail: String? = nil, badge: String? = nil, info: String? = nil,
         isDependent: Bool = false, isAvailable: Bool = true, isOn: Binding<Bool>,
         @ViewBuilder accessory: () -> Accessory) {
        self.title = title
        self.detail = detail
        self.badge = badge
        self.info = info
        self.isDependent = isDependent
        self.isAvailable = isAvailable
        _isOn = isOn
        self.accessory = accessory()
    }

    var body: some View {
        SettingsRow(title, detail: detail, badge: badge, info: info,
                    isDependent: isDependent, isAvailable: isAvailable) {
            HStack(spacing: 12) {
                accessory
                Toggle("", isOn: committed)
                    .toggleStyle(.switch)
                    .controlSize(.small)
                    .labelsHidden()
                    .disabled(!isAvailable)
                    .accessibilityLabel(title)
                    .accessibilityHint([badge, detail].compactMap { $0 }.joined(separator: ". "))
            }
        }
        .background(HisingenTheme.ink.opacity(hovered && isEnabled && isAvailable ? 0.04 : 0))
        .contentShape(Rectangle())
        // The row hosts a switch, so it cannot be a Button. The switch keeps keyboard focus and
        // its own accessible name; this gives the pointer the whole row.
        .onTapGesture { if isAvailable { committed.wrappedValue.toggle() } }
        .onHover { hovered = $0 }
        .hisAnimation(Motion.interaction, value: hovered)
    }

    /// The reader's own press gets the tap. A value that changes by itself, such as twenty switches
    /// following a preset, stays silent.
    private var committed: Binding<Bool> {
        Binding(get: { isOn }, set: { value in
            isOn = value
            NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
        })
    }
}

extension SettingsToggleRow where Accessory == EmptyView {
    init(_ title: String, detail: String? = nil, badge: String? = nil, info: String? = nil,
         isDependent: Bool = false, isAvailable: Bool = true, isOn: Binding<Bool>) {
        self.init(title, detail: detail, badge: badge, info: info, isDependent: isDependent,
                  isAvailable: isAvailable, isOn: isOn) { EmptyView() }
    }
}

/// One choice from a list. The menu hugs its value so every row ends on the same edge.
@MainActor
struct SettingsPickerRow<Value: Hashable>: View {
    let title: String
    var detail: String?
    var isDependent = false
    @Binding var selection: Value
    let options: [Value]
    let label: (Value) -> String

    init(_ title: String, detail: String? = nil, isDependent: Bool = false,
         selection: Binding<Value>, options: [Value], label: @escaping (Value) -> String) {
        self.title = title
        self.detail = detail
        self.isDependent = isDependent
        _selection = selection
        self.options = options
        self.label = label
    }

    var body: some View {
        SettingsRow(title, detail: detail, isDependent: isDependent) {
            SettingsMenuPicker(title, selection: $selection, options: options, label: label)
        }
    }
}

/// The menu inside a ``SettingsPickerRow``, for a row that carries more than one of them.
@MainActor
struct SettingsMenuPicker<Value: Hashable>: View {
    let title: String
    @Binding var selection: Value
    let options: [Value]
    let label: (Value) -> String

    init(_ title: String, selection: Binding<Value>, options: [Value], label: @escaping (Value) -> String) {
        self.title = title
        _selection = selection
        self.options = options
        self.label = label
    }

    var body: some View {
        SettingsMenu(label(selection), name: title, value: label(selection), symbol: "chevron.up.chevron.down") {
            Picker(title, selection: $selection) {
                ForEach(options, id: \.self) { Text(label($0)).tag($0) }
            }
            .pickerStyle(.inline)
            .labelsHidden()
        }
    }
}

/// A menu drawn flat and square in the panel's own type, following the reader's text size. The
/// system's pop-up button does neither.
@MainActor
struct SettingsMenu<Items: View>: View {
    let label: String
    /// Spoken instead of the label, which often is only the current value.
    var name: String?
    var value: String?
    var symbol = "chevron.down"
    @ViewBuilder var items: Items

    @Environment(\.isEnabled) private var isEnabled
    @State private var hovered = false

    init(_ label: String, name: String? = nil, value: String? = nil, symbol: String = "chevron.down",
         @ViewBuilder items: () -> Items) {
        self.label = label
        self.name = name
        self.value = value
        self.symbol = symbol
        self.items = items()
    }

    var body: some View {
        Menu {
            items
        } label: {
            HStack(spacing: 8) {
                Text(label).hisType(.label).lineLimit(1)
                Image(systemName: symbol).hisType(.micro).accessibilityHidden(true)
            }
            .foregroundStyle(isEnabled ? HisingenTheme.ink : HisingenTheme.inkMuted)
            .padding(.horizontal, 9)
            .frame(minHeight: 26)
            .background(HisingenTheme.palette.studioFill)
            .overlay { Rectangle().strokeBorder(HisingenTheme.ink.opacity(hovered && isEnabled ? 0.35 : 0), lineWidth: 1) }
            .contentShape(Rectangle())
        }
        .menuStyle(.button)
        .buttonStyle(.pressable)
        .menuIndicator(.hidden)
        .fixedSize()
        .onHover { hovered = $0 }
        .hisAnimation(Motion.interaction, value: hovered)
        .accessibilityLabel(name ?? label)
        .accessibilityValue(value ?? "")
    }
}

/// A typed value that saves when the reader presses Return or leaves the field, like every other
/// setting. `commit` returns why a value was refused, and the field keeps what was typed.
@MainActor
struct SettingsFieldRow: View {
    let title: String
    var detail: String?
    var placeholder: String
    var unit: String?
    var width: CGFloat
    var isDependent = false
    /// The saved value; the field follows it whenever it is not being edited.
    let value: String
    let commit: (String) -> String?

    @State private var text = ""
    @State private var problem: String?
    @FocusState private var focused: Bool
    @Environment(\.preferencesStore) private var preferences
    /// Which set of values the field was opened on. After an undo or an import, what is still typed
    /// here belongs to the values that were replaced.
    @State private var openedOn: Int?

    init(_ title: String, detail: String? = nil, placeholder: String = "", unit: String? = nil,
         width: CGFloat = 90, isDependent: Bool = false, value: String, commit: @escaping (String) -> String?) {
        self.title = title
        self.detail = detail
        self.placeholder = placeholder
        self.unit = unit
        self.width = width
        self.isDependent = isDependent
        self.value = value
        self.commit = commit
        _text = State(initialValue: value)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            SettingsRow(title, detail: detail, isDependent: isDependent) {
                HStack(spacing: 6) {
                    HisTextField(placeholder, text: $text)
                        .focused($focused)
                        .multilineTextAlignment(unit == nil ? .leading : .trailing)
                        .frame(width: width)
                        .onSubmit(save)
                        .accessibilityLabel(title)
                    if let unit {
                        // One width for every short unit, so fields in a column share their edges.
                        Text(unit).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                            .frame(minWidth: 26, alignment: .leading)
                    }
                }
            }
            if let problem { InlineValidationLabel(message: problem).padding(.vertical, 4) }
        }
        .onChange(of: focused) { _, isFocused in if !isFocused { save() } }
        .onChange(of: value) { _, saved in if !focused { text = saved; problem = nil } }
        .onAppear { openedOn = preferences.settingsHistory.replacements }
        .onDisappear { if openedOn == preferences.settingsHistory.replacements { save() } }
    }

    private func save() {
        guard text != value else {
            problem = nil
            return
        }
        problem = commit(text.trimmingCharacters(in: .whitespacesAndNewlines))
    }
}

/// One line of a sign-in or setup form: its name, what it is for, and a field as wide as the page,
/// because addresses, keys and tokens are long. Values that save by themselves use ``SettingsFieldRow``.
@MainActor
struct SettingsEntryField<Field: View>: View {
    let title: String
    var detail: String?
    @ViewBuilder var field: Field

    init(_ title: String, detail: String? = nil, @ViewBuilder field: () -> Field) {
        self.title = title
        self.detail = detail
        self.field = field()
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            VStack(alignment: .leading, spacing: 2) {
                Text(title).hisType(.body).foregroundStyle(HisingenTheme.ink)
                if let detail {
                    Text(detail)
                        .hisType(.label)
                        .hisCaptionLeading()
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            field
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}

/// How an export, an import or a maintenance run ended.
@MainActor
struct SettingsFeedbackLine: View {
    let message: String
    var isError = false

    var body: some View {
        Label(message, systemImage: isError ? "exclamationmark.triangle" : "checkmark.circle")
            .hisType(.label)
            .foregroundStyle(isError ? HisingenTheme.semanticCritical : HisingenTheme.semanticGood)
            .textSelection(.enabled)
            .fixedSize(horizontal: false, vertical: true)
            .padding(.vertical, 8)
            .transition(.hisDrop)
    }
}

/// A row whose control does something once instead of holding a value.
@MainActor
struct SettingsActionRow: View {
    let title: String
    var detail: String?
    let button: String
    var isDestructive = false
    /// The button's spoken name when its short title alone would not say what it acts on.
    var accessibilityName: String?
    let action: () -> Void

    var body: some View {
        SettingsRow(title, detail: detail) {
            Button(role: isDestructive ? .destructive : nil, action: action) { Text(button) }
                .buttonStyle(.hisSecondary(isDestructive ? HisingenTheme.semanticCritical : nil))
                .controlSize(.small)
                .fixedSize()
                .accessibilityLabel(accessibilityName ?? L10n.format("%@: %@", title, button))
        }
    }
}

extension View {
    /// Gives a `NavigationRow` the height and hairline of the rows around it.
    func settingsNavigationRow() -> some View {
        padding(.vertical, SettingsMetrics.rowPadding)
            .frame(minHeight: 42)
            .overlay(alignment: .bottom) { PanelRule() }
    }
}

/// Groups rows inside a card.
@MainActor
struct SettingsGroupHeading: View {
    let title: String
    init(_ title: String) { self.title = title }

    var body: some View {
        Text(title)
            .hisType(.subhead)
            .foregroundStyle(HisingenTheme.ink)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.top, 22)
            .padding(.bottom, 4)
            .accessibilityAddTraits(.isHeader)
    }
}

/// Explanatory text under a heading or a group of rows.
@MainActor
struct SettingsNote: View {
    let text: String
    init(_ text: String) { self.text = text }

    var body: some View {
        Text(text)
            .hisType(.label)
            .hisCaptionLeading()
            .foregroundStyle(HisingenTheme.inkMuted)
            .fixedSize(horizontal: false, vertical: true)
            .frame(maxWidth: .infinity, alignment: .leading)
    }
}

@MainActor
struct SettingsBadge: View {
    let text: String
    init(_ text: String) { self.text = text }

    var body: some View {
        Text(text)
            .hisType(.micro, weight: .semibold)
            .padding(.horizontal, 5)
            .padding(.vertical, 1.5)
            .background(HisingenTheme.palette.studioFill)
            .foregroundStyle(HisingenTheme.inkMuted)
            .fixedSize()
    }
}

/// Something the reader should know or fix, with the button that fixes it.
@MainActor
struct SettingsNotice: View {
    let symbol: String
    let title: String
    var detail: String?
    var tint: Color?
    var button: String?
    var action: () -> Void = {}

    var body: some View {
        HStack(alignment: .center, spacing: 10) {
            HisSymbol(symbol)
                .hisType(.body)
                .foregroundStyle(tint ?? HisingenTheme.semanticWarning)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(title).hisType(.body).foregroundStyle(HisingenTheme.ink)
                if let detail {
                    Text(detail).hisType(.label).hisCaptionLeading().foregroundStyle(HisingenTheme.inkMuted)
                }
            }
            .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 8)
            if let button {
                Button(button, action: action)
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                    .fixedSize()
            }
        }
        .padding(10)
        .hisNotice(tint ?? HisingenTheme.semanticWarning)
        .accessibilityElement(children: .contain)
    }
}

/// The heading of a Settings card with an optional trailing action, over its rows.
@MainActor
struct SettingsCard<Accessory: View, Content: View>: View {
    let title: String
    var note: String?
    @ViewBuilder var accessory: Accessory
    @ViewBuilder var content: Content

    init(_ title: String, note: String? = nil,
         @ViewBuilder accessory: () -> Accessory, @ViewBuilder content: () -> Content) {
        self.title = title
        self.note = note
        self.accessory = accessory()
        self.content = content()
    }

    @Environment(\.settingsPageTitle) private var pageTitle
    @Environment(\.colorSchemeContrast) private var contrast

    var body: some View {
        // The page has one left edge. Only Increase Contrast draws a box, which needs the inset.
        VStack(alignment: .leading, spacing: 0) {
            if title != pageTitle {
                CardHeaderWithAccessory(
                    heading: CardHeader(symbol: "gearshape", title: title, color: HisingenTheme.ink)
                ) { accessory }
            }
            if let note { SettingsNote(note).padding(.top, title == pageTitle ? 0 : 6) }
            VStack(alignment: .leading, spacing: 0) { content }
                .padding(.top, title == pageTitle && note == nil ? 0 : 8)
        }
        .padding(.horizontal, contrast == .increased ? HisingenTheme.cardPadding : 0)
        .padding(.bottom, HisingenTheme.cardPadding)
        // Without a heading of its own the card's note belongs right under the page name.
        .padding(.top, title == pageTitle && note != nil && contrast != .increased ? 0 : HisingenTheme.cardPadding)
        .frame(maxWidth: .infinity, alignment: .leading)
        .overlay { HisingenTheme.cardBoundary(increasedContrast: contrast == .increased) }
    }
}

extension SettingsCard where Accessory == EmptyView {
    init(_ title: String, note: String? = nil, @ViewBuilder content: () -> Content) {
        self.init(title, note: note, accessory: { EmptyView() }, content: content)
    }
}
