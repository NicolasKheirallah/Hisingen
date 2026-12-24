import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension HisingenContentView {
    // MARK: - Instrument layer: gestures

    /// Pull-to-refresh threshold in points — deep enough that a scroll that happens to end at
    /// the top never commits, shallow enough to reach with a thumb on a trackpad.
    static let pullThreshold: CGFloat = 56
    /// The nominal page width for tab-swipe projection. Tabs are not literally pages, but the
    /// projection needs a distance scale, and the width on screen is the honest one.
    var swipePageWidth: CGFloat { max(windowWidth, HisingenTheme.layoutWidth) }

    /// The visible tab list and the current index into it, shared by the swipe gesture and
    /// the tab bar so the two can never disagree about what "next tab" means.
    var swipeTabs: [TabRef] {
        tabComposition.visibleTabs()
    }

    /// The one drag coordinator for the panel: latches to an axis on the first dominant
    /// movement, tracks the pull with rubber-band physics at the scroll top, tracks the tab
    /// swipe everywhere else, and commits by release velocity — position alone never commits.
    var panelDragGesture: some Gesture {
        DragGesture(minimumDistance: 18, coordinateSpace: .global)
            .onChanged { value in
                guard !reorderDragActive else { return }
                let dx = value.translation.width
                let dy = value.translation.height
                if gesture.dragAxis == nil, abs(dx) > 14 || abs(dy) > 14 {
                    gesture.dragAxis = abs(dx) > abs(dy) * 1.3 ? .horizontal : .vertical
                }
                switch gesture.dragAxis {
                case .horizontal:
                    trackSwipe(dx)
                case .vertical:
                    trackPull(dy)
                case nil:
                    break
                }
            }
            .onEnded { value in
                defer { gesture.dragAxis = nil }
                switch gesture.dragAxis {
                case .horizontal:
                    finishSwipe(translation: value.translation.width, velocity: value.velocity.width)
                case .vertical:
                    finishPull(translation: value.translation.height, velocity: value.velocity.height)
                case nil:
                    break
                }
            }
    }

    /// Follows a downward pull from either the mouse or the trackpad.
    func trackPull(_ translation: CGFloat) {
        guard gesture.acceptsPull(translation: translation) else { return }
        let pulled = InstrumentMath.rubberBandDisplacement(overshoot: translation, dimension: 300)
        if pulled >= Self.pullThreshold, !gesture.pullArmed {
            gesture.pullArmed = true
            NSHapticFeedbackManager.defaultPerformer.perform(.alignment, performanceTime: .now)
        } else if pulled < Self.pullThreshold * 0.85, gesture.pullArmed {
            gesture.pullArmed = false
        }
        gesture.pullDistance = pulled
    }

    func finishPull(translation: CGFloat, velocity: CGFloat) {
        let distance = gesture.pullDistanceAtRelease(translation: translation)
        let commits = distance > 0 && InstrumentMath.pullRefreshShouldCommit(
            dragDistance: distance, releaseVelocity: velocity, threshold: Self.pullThreshold)
        gesture.pullArmed = false
        if gesture.pullDistance > 0 {
            withAnimation(Motion.resolveCrossfade(Motion.flick)) { gesture.pullDistance = 0 }
        }
        guard commits else { return }
        NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
        requestRefresh()
    }

    func requestRefresh() {
        // A pull while the account is blocked or a refresh is running has nothing to start.
        guard PanelRefreshStatus(signInRequired: signInRequired, diagnostics: diagnostics)
            .reason(at: Date()) == nil else { return }
        refreshRequest += 1
        onRefresh()
    }

    /// Follows a swipe from either the mouse or the trackpad.
    func trackSwipe(_ translation: CGFloat) {
        let tabs = swipeTabs
        let destination = (tabs.firstIndex(of: currentTab) ?? 0) + (translation < 0 ? 1 : -1)
        gesture.swipeHasDestination = tabs.indices.contains(destination)
        gesture.swipeTranslation = translation
    }

    /// Lets the page go. It either springs home, or the next page pushes it out the way it was
    /// already moving; both start at the speed the hand had.
    func finishSwipe(translation: CGFloat, velocity: CGFloat) {
        let tabs = swipeTabs
        let current = tabs.firstIndex(of: currentTab)
        let target = current.flatMap {
            InstrumentMath.projectedTab(currentIndex: $0, count: tabs.count, translation: translation,
                                        releaseVelocity: velocity, pageWidth: swipePageWidth)
        }
        guard let current, let target, target != current else {
            withAnimation(Motion.resolve(Motion.flick(velocity: velocity, from: translation, to: 0))) {
                gesture.swipeTranslation = nil
            }
            return
        }
        NSHapticFeedbackManager.defaultPerformer.perform(.alignment, performanceTime: .now)
        let direction: CGFloat = target > current ? 1 : -1
        let distance = direction * swipePageWidth
        let push = Motion.flick(velocity: velocity * 0.35, from: 0, to: -distance)
        tabTravel.prepare(distance: reduceMotion ? 0 : distance, animation: push, isPush: !reduceMotion)
        withAnimation(Motion.resolve(push)) {
            gesture.swipeTranslation = nil
            select(tabs[target], prepared: true)
        }
    }
}
