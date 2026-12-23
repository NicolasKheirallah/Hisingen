import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite struct CommandDraftTests {
    @Test func keepsTheChoiceWhileTheCommandIsOnItsWay() {
        var draft = CommandDraft<Int>()
        draft.edit(85)
        #expect(draft.commit(over: 80) == 85)
        draft.expire(commandIsRunning: true)
        #expect(draft.value == 85)
        draft.resolve(succeeded: true)
        #expect(draft.value == 85, "An accepted command waits for the car's own report")
    }

    @Test func letsGoOfAValueTheCarRefused() {
        var draft = CommandDraft<Bool>()
        draft.edit(true)
        _ = draft.commit(over: false)
        draft.resolve(succeeded: false)
        #expect(draft == CommandDraft())
    }

    @Test func aCommandThatNeverReportsDoesNotHoldTheDraftForGood() {
        var draft = CommandDraft<Int>()
        draft.edit(16)
        _ = draft.commit(over: 10)
        #expect(draft.patience == .seconds(3))
        draft.expire(commandIsRunning: false)
        #expect(draft.value == nil)
    }

    @Test func sendsNothingForTheValueTheCarAlreadyHas() {
        var draft = CommandDraft<Int>()
        draft.edit(80)
        #expect(draft.commit(over: 80) == nil)
        #expect(draft == CommandDraft())
    }

    @Test func sendsOnceAndIgnoresAResultForSomeoneElse() {
        var draft = CommandDraft<Int>()
        draft.edit(90)
        #expect(draft.commit(over: nil) == 90)
        #expect(draft.commit(over: nil) == nil)
        draft.edit(95)
        draft.resolve(succeeded: false)
        #expect(draft.value == 95, "A late result must not undo a newer choice")
    }
}

@Suite struct ChargerLimitChoiceTests {
    private let choices = [6, 10, 16, 32]

    @Test func anUnreportedLimitIsNeverShownOrSent() {
        let choice = ChargerLimitChoice(choices: choices, reportedAmps: nil, selected: nil)
        #expect(choice.shown == nil)
        #expect(choice.pending == nil)
        #expect(choice.neighbour(1) == nil)
        #expect(ChargerLimitChoice(choices: choices, reportedAmps: nil, selected: 10).pending == 10)
    }

    @Test func onlyAChangeIsSent() {
        #expect(ChargerLimitChoice(choices: choices, reportedAmps: 16, selected: nil).pending == nil)
        #expect(ChargerLimitChoice(choices: choices, reportedAmps: 16, selected: 16).pending == nil)
        let up = ChargerLimitChoice(choices: choices, reportedAmps: 16, selected: nil)
        #expect(up.shown == 16)
        #expect(up.neighbour(1) == 32)
        #expect(ChargerLimitChoice(choices: choices, reportedAmps: 32, selected: nil).neighbour(1) == nil)
    }
}
