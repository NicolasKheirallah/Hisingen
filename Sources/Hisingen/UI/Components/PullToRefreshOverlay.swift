import SwiftUI
@testable import HisingenSupport

/// The pull-to-refresh affordance at the panel's top edge: a small chip that arrives with the
/// pull, winds its arrow as the distance grows, and takes the accent once letting go will refresh.
/// The footer's arrow takes over from there and turns until the refresh is done.
@MainActor
struct PullToRefreshOverlay: View {
    /// Rubber-banded distance the reader has pulled, in points.
    let pullDistance: CGFloat
    /// Distance at which a release commits.
    let threshold: CGFloat

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var progress: CGFloat {
        min(1, max(0, pullDistance / threshold))
    }

    /// Three quarters of a turn, wound up as the pull approaches the threshold.
    private var windUp: Angle {
        guard !reduceMotion else { return .zero }
        return Angle(degrees: -270 * Double(1 - progress))
    }

    var body: some View {
        HStack(spacing: 5) {
            Image(systemName: "arrow.clockwise")
                .hisType(.caption, weight: .semibold)
                .rotationEffect(windUp)
            Text(progress >= 1 ? L10n.text("Release to refresh") : L10n.text("Pull to refresh"))
                .hisType(.caption, weight: .medium)
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 5)
        // The status-label radius, not a capsule: this chip reports state ("pull", "release"),
        // and the house rule is that nothing is pill-shaped by default.
        .background(HisingenTheme.chipFill, in: RoundedRectangle(cornerRadius: HisingenTheme.statusChipRadius, style: .continuous))
        .overlay {
            RoundedRectangle(cornerRadius: HisingenTheme.statusChipRadius, style: .continuous)
                .stroke(
                    progress >= 1 ? HisingenTheme.accent.opacity(0.55) : Color.primary.opacity(0.12),
                    lineWidth: 1
                )
        }
        .foregroundStyle(progress >= 1 ? HisingenTheme.accent : HisingenTheme.inkMuted)
        .contentTransition(.opacity)
        .shadow(color: HisingenTheme.shadowTint(0.10), radius: 4, y: 2)
        .opacity(min(1, progress * 2.5))
        .scaleEffect(reduceMotion ? 1 : 0.85 + 0.15 * progress)
        .offset(y: reduceMotion ? 4 : -8 + 12 * progress)
        .frame(maxWidth: .infinity)
        .hisAnimation(Motion.interaction, value: progress >= 1)
        .allowsHitTesting(false)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(progress >= 1 ? L10n.text("Release to refresh") : L10n.text("Pull to refresh"))
        .accessibilityHidden(true)
    }
}
