import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Plan's opening answer: when the car is leaving, and whether charging will be done by then.
///
/// The time is the car's next reported departure. With none reported, the reader can pick a time
/// to check against; that choice stays in the panel and is never sent to the car.
@MainActor
struct PlanDeparture: View {
    let state: VehicleState
    let onRefresh: () -> Void
    var refreshStatus = PanelRefreshStatus()
    @State private var editing = false
    @Binding var fallbackDeparture: Date
    @Binding var checkedDeparture: Date?

    private var scheduledDeparture: Date? {
        PlanTimeline.entries(for: state).first { $0.schedule.kind == .departure }?.next
    }

    private var departure: Binding<Date> {
        Binding(get: { checkedDeparture ?? scheduledDeparture ?? fallbackDeparture },
                set: { checkedDeparture = $0 })
    }

    static func dayText(_ date: Date) -> String {
        let calendar = Calendar.current
        if calendar.isDateInToday(date) { return L10n.text("Today") }
        if calendar.isDateInTomorrow(date) { return L10n.text("Tomorrow") }
        return Format.dateFormatter.string(from: date)
    }

    var body: some View {
        let when = departure.wrappedValue
        let assessment = VehicleReadiness.assessDeparture(state, departure: when)
        let reported = scheduledDeparture != nil && checkedDeparture == nil
        VStack(alignment: .leading, spacing: 6) {
            Text(reported ? L10n.text("Departure") : L10n.text("Check charging before departure"))
                .hisType(.subhead)
                .foregroundStyle(HisingenTheme.inkMuted)
                .accessibilityAddTraits(.isHeader)
            if editing {
                DatePicker(L10n.text("Departure"), selection: departure, in: Date()...,
                           displayedComponents: [.date, .hourAndMinute])
                    .labelsHidden()
                    .datePickerStyle(.stepperField)
                HStack {
                    Button(L10n.text("Done")) { editing = false }
                        .buttonStyle(.hisSecondary)
                    Button(L10n.text("Reset")) {
                        checkedDeparture = nil
                        fallbackDeparture = Date().addingTimeInterval(3_600)
                        editing = false
                    }
                    .buttonStyle(.hisSecondary)
                }
            } else {
                Button {
                    editing = true
                } label: {
                    HStack(alignment: .firstTextBaseline, spacing: 10) {
                        Text(Format.timeFormatter.string(from: when))
                            .hisType(size: 44, relativeTo: .largeTitle)
                            .monospacedDigit()
                        Text(Self.dayText(when))
                            .hisType(.subhead)
                            .foregroundStyle(HisingenTheme.inkMuted)
                        Image(systemName: "square.and.pencil").hisSymbolSize(14)
                    }
                }
                .buttonStyle(.plain)
                .help(L10n.text("Check charging before departure"))
                .accessibilityLabel(L10n.text("Check charging before departure"))
                .accessibilityValue(Format.dateTimeFormatter.string(from: when))
            }
            if let destination = assessment.estimateDestination {
                Text([destination, assessment.completion.map { Format.dateTimeFormatter.string(from: $0) }]
                    .compactMap { $0 }.joined(separator: " · "))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
            }
            // The message names the reading that is missing; the button beside it asks for one.
            HStack(alignment: .firstTextBaseline, spacing: 12) {
                Text(assessment.message)
                    .hisType(.subhead)
                    .foregroundStyle(HisingenTheme.ink)
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: .infinity, alignment: .leading)
                if !assessment.missingInputs.isEmpty {
                    TimelineView(.explicit(refreshStatus.updates)) { context in
                        if let reason = refreshStatus.reason(at: context.date) {
                            Text(reason)
                                .hisType(.label)
                                .fixedSize(horizontal: false, vertical: true)
                        } else {
                            Button(L10n.text("Refresh"), action: onRefresh)
                                .buttonStyle(.hisSecondary)
                        }
                    }
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .contain)
    }
}

/// The next 24 hours on one hairline ruler: charging windows as gold bands (solid while the car
/// charges), climate timers as ink marks, departure as a tick. A picture of the schedule list
/// below it, so it carries no controls of its own.
@MainActor
struct PlanDayTimeline: View {
    let state: VehicleState
    var now: Date = Date()

    var homeWindows: [HomePlannedWindow] = []

    private static let span: TimeInterval = 24 * 3_600

    struct Band: Hashable { let start: CGFloat; let end: CGFloat; let live: Bool }
    struct Mark: Hashable { let at: CGFloat; let kind: ScheduleKind }

    private var entries: [PlanTimeline.Entry] { PlanTimeline.entries(for: state, now: now) }

    private func fraction(_ date: Date) -> CGFloat {
        CGFloat(min(max(date.timeIntervalSince(now) / Self.span, 0), 1))
    }

    static func windowEnd(after start: Date, hour: Int?, minute: Int?, calendar: Calendar = .current) -> Date? {
        guard let hour, (0..<24).contains(hour), (0..<60).contains(minute ?? 0) else { return nil }
        return calendar.nextDate(after: start, matching: DateComponents(hour: hour, minute: minute ?? 0, second: 0),
                                 matchingPolicy: .nextTime)
    }

    private var bands: [Band] {
        var out: [Band] = []
        if state.isCharging, state.hasFreshReading(.charging, now: now),
           let reported = state.reportedDate(for: .charging),
           let minutes = state.remainingChargingMinutes, minutes > 0 {
            let finish = reported.addingTimeInterval(Double(minutes) * 60)
            if finish > now {
                out.append(Band(start: 0, end: fraction(finish), live: true))
            }
        }
        for end in PlanTimeline.openWindowEnds(for: state, at: now) {
            out.append(Band(start: 0, end: fraction(end), live: false))
        }
        for entry in entries where entry.schedule.kind == .globalCharging || entry.schedule.kind == .locationCharging {
            guard let start = entry.next, start.timeIntervalSince(now) < Self.span,
                  let end = Self.windowEnd(after: start, hour: entry.schedule.endHour,
                                           minute: entry.schedule.endMinute) else { continue }
            out.append(Band(start: fraction(start), end: fraction(end), live: false))
        }
        return out
    }

    private var marks: [Mark] {
        entries.compactMap { entry in
            guard entry.schedule.kind == .climate || entry.schedule.kind == .departure || entry.schedule.endHour == nil,
                  let next = entry.next, next.timeIntervalSince(now) < Self.span else { return nil }
            return Mark(at: fraction(next), kind: entry.schedule.kind)
        }
    }

    private var spokenSummary: String {
        let vehicle = entries.compactMap { entry -> String? in
            guard let next = entry.next, next.timeIntervalSince(now) < Self.span else { return nil }
            return "\(entry.schedule.kind.title) \(Format.timeFormatter.string(from: next))"
        }
        let home = homeWindows.map {
            L10n.text("Home charging plan") + " " + L10n.format("%@ to %@",
                Format.dateTimeFormatter.string(from: $0.start), Format.dateTimeFormatter.string(from: $0.end))
        }
        let open = PlanTimeline.openWindowEnds(for: state, at: now).map {
            L10n.format("Charging window open until %@", Format.timeFormatter.string(from: $0))
        }
        return (open + vehicle + home).joined(separator: ", ")
    }

    var body: some View {
        let bands = bands
        let marks = marks
        VStack(alignment: .leading, spacing: 6) {
            GeometryReader { proxy in
                let width = proxy.size.width
                ZStack(alignment: .topLeading) {
                    Rectangle()
                        .fill(HisingenTheme.hairline)
                        .frame(height: 1)
                        .offset(y: 13)
                    ForEach(bands.indices, id: \.self) { index in
                        let band = bands[index]
                        Rectangle()
                            .fill(HisingenTheme.liveSignal.opacity(band.live ? 1 : 0.45))
                            .frame(width: max(2, (band.end - band.start) * width), height: 8)
                            .offset(x: band.start * width, y: 9.5)
                    }
                    ForEach(marks.indices, id: \.self) { index in
                        let mark = marks[index]
                        Rectangle()
                            .fill(HisingenTheme.ink)
                            .frame(width: mark.kind == .departure ? 2 : 6, height: mark.kind == .departure ? 22 : 8)
                            .offset(x: min(max(mark.at * width - 1, 0), width - 2),
                                    y: mark.kind == .departure ? 2 : 9.5)
                    }
                    ForEach(homeWindows.indices, id: \.self) { index in
                        let window = homeWindows[index]
                        Rectangle()
                            .fill(HisingenTheme.ink)
                            .frame(width: max(1, (fraction(window.end) - fraction(window.start)) * width), height: 3)
                            .offset(x: fraction(window.start) * width, y: 23)
                    }
                    // Now, at the left edge.
                    Rectangle()
                        .fill(HisingenTheme.ink)
                        .frame(width: 1, height: 14)
                        .offset(y: 6)
                }
            }
            .frame(height: 26)

            GeometryReader { proxy in
                let width = proxy.size.width
                ZStack(alignment: .topLeading) {
                    ForEach([0, 6, 12, 18, 24], id: \.self) { hours in
                        let date = now.addingTimeInterval(Double(hours) * 3_600)
                        Text(hours == 0 ? L10n.text("Now") : Format.localizedDateFormatter(hourOnly: true).string(from: date))
                            .hisType(.micro)
                            .monospacedDigit()
                            .foregroundStyle(HisingenTheme.inkMuted)
                            .fixedSize()
                            .alignmentGuide(.leading) { d in
                                let x = CGFloat(hours) / 24 * width
                                return hours == 0 ? -x : (hours == 24 ? d.width - x : d.width / 2 - x)
                            }
                    }
                }
            }
            .frame(height: 14)

            if !homeWindows.isEmpty {
                legend(HisingenTheme.ink, L10n.text("Home charging plan"), width: 18)
            }
            if !bands.isEmpty || !marks.isEmpty {
                HStack(spacing: 14) {
                    if !bands.isEmpty { legend(HisingenTheme.liveSignal.opacity(0.45), L10n.text("Charging Window"), width: 10) }
                    if marks.contains(where: { $0.kind == .climate }) { legend(HisingenTheme.ink, L10n.text("Cabin Climate"), width: 6) }
                    if marks.contains(where: { $0.kind == .departure }) { legend(HisingenTheme.ink, L10n.text("Departure"), width: 2) }
                }
                .padding(.top, 2)
            }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(L10n.text("Schedules"))
        .accessibilityValue(spokenSummary)
    }

    private func legend(_ color: Color, _ title: String, width: CGFloat) -> some View {
        HStack(spacing: 5) {
            Rectangle().fill(color).frame(width: width, height: 8)
            Text(title)
                .hisType(.label)
                .foregroundStyle(HisingenTheme.inkMuted)
        }
    }
}

@MainActor
struct PairedPlanTimeline: View {
    let state: VehicleState
    let now: Date
    @ObservedObject var model: HomeChargingModel

    static func windows(model: HomeChargingModel, vin: String, now: Date) -> [HomePlannedWindow] {
        guard model.link == .live, let pairing = model.pairing, pairing.isPaired(toVehicle: vin),
              let record = model.planRecord, record.chargerID == pairing.chargerID,
              HomeChargingOwnership.isHomeAssistantOwned(vin: vin, record: record, now: now),
              let status = model.planStatus, status.planID == record.planID,
              !status.phase.isTerminal, !status.isHeld, !status.hasOverride else { return [] }
        return status.windows.filter {
            $0.start < $0.end && $0.end > now && $0.start < now.addingTimeInterval(86_400)
        }
    }

    var body: some View {
        PlanDayTimeline(state: state, now: now, homeWindows: Self.windows(
            model: model, vin: state.identity.vin, now: now))
    }
}

struct PanelRefreshStatus {
    var signInRequired = false
    var diagnostics: DiagnosticsSnapshot?

    var updates: [Date] {
        let now = Date()
        guard let until = diagnostics?.rateLimitedUntil, until > now else { return [now] }
        return [now, until]
    }

    func reason(at now: Date) -> String? {
        if signInRequired { return L10n.text("Sign in required") }
        guard let diagnostics else { return nil }
        if !diagnostics.networkAvailable { return L10n.text("You are offline") }
        if let until = diagnostics.rateLimitedUntil, until > now {
            return L10n.format("Try again at %@", Format.dateTimeFormatter.string(from: until))
        }
        if diagnostics.refreshInProgress { return L10n.text("Refreshing…") }
        return nil
    }
}
