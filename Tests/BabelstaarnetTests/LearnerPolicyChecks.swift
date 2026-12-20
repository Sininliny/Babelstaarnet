import BabelPolicy
import Foundation

/// The learner model's C port (Shared/BabelPolicy/LearnerModel.c) against the
/// C# reference's numbers in Tests/Shared/learner-model.json.
@main enum LearnerPolicyChecks {
    static func main() throws {
        let shared = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("Shared")
        let root = try JSONSerialization.jsonObject(with: Data(contentsOf: shared.appendingPathComponent("learner-model.json"))) as! [String: Any]
        func number(_ value: Any?) -> Double { (value as? NSNumber)?.doubleValue ?? .nan }
        func near(_ expected: Any?, _ actual: Double) -> Bool {
            let e = number(expected)
            return e.isNaN ? actual.isNaN : abs(e - actual) <= 1e-9 * max(1, abs(actual))
        }
        func flag(_ value: Any?) -> Int32 { (value as! Bool) ? 1 : 0 }
        var count = 0
        precondition(near(root["startingAbility"], bp_starting_ability()), "Starting ability")

        for run in root["memory"] as! [[String: Any]] {
            var memory = bp_word_memory()
            bp_memory_init(&memory, Int32(run["start"] as! Int), number(run["at"]))
            for step in run["steps"] as! [[String: Any]] {
                let at = number(step["at"]), later = number(step["later"]), trust = number(step["trust"])
                var credited: Int32 = 0
                switch step["op"] as! String {
                case "hover": bp_memory_hovered(&memory, at)
                case "known": bp_memory_marked(&memory, 1, at)
                case "unknown": bp_memory_marked(&memory, 0, at)
                case "review": bp_memory_reviewed(&memory, flag(step["flag"]), at)
                case "probe": bp_memory_probed(&memory, flag(step["flag"]), at, trust, number(step["required"]))
                default: credited = bp_memory_skipped(&memory, trust, at)
                }
                precondition(credited == flag(step["credited"]), "Skip credit")
                precondition(near(step["halfLife"], memory.half_life), "Half-life")
                precondition(near(step["evidence"], memory.probe_evidence), "Probe evidence")
                precondition(memory.confirmed == flag(step["confirmed"]), "Confirmation")
                precondition(near(step["lastEvidence"], memory.last_evidence), "Last evidence")
                precondition(near(step["recall"], bp_memory_recall(&memory, later)), "Recall")
                precondition(near(step["due"], bp_memory_due(&memory, 0.9)), "Due date")
                let help = Int(bp_memory_help(&memory, later)), level = Int(bp_memory_level(&memory, later))
                precondition(help == step["help"] as! Int, "Help")
                precondition(level == step["level"] as! Int, "Level")
                precondition(bp_memory_pass_counts(&memory, later) == flag(step["passCounts"]), "Probe spacing")
                count += 1
            }
        }

        var behaviour = bp_behaviour()
        bp_behaviour_init(&behaviour)
        let behaviourCases = root["behaviour"] as! [String: Any]
        var x = [Double](repeating: 0, count: Int(BP_BEHAVIOUR_FEATURES))
        for session in behaviourCases["sessions"] as! [[String: Any]] {
            let words = Int32(session["words"] as! Int), dwell = number(session["dwell"]), exit = number(session["exit"])
            bp_behaviour_features(&behaviour, words, Int32(session["unknown"] as! Int), dwell, exit, number(session["forward"]),
                Int32(session["regressions"] as! Int), flag(session["scrolled"]), &x)
            let expected = session["features"] as! [Any]
            precondition(x.indices.allSatisfy { near(expected[$0], x[$0]) }, "Session features")
            precondition(bp_behaviour_parked(Int32(session["hovered"] as! Int), number(session["speed"])) == flag(session["parked"]), "Parked session")
            precondition(near(session["trust"], bp_behaviour_trust(&behaviour, x)), "Session trust")
            if let train = session["train"] as? Bool { bp_behaviour_train(&behaviour, x, train ? 1 : 0) }
            bp_behaviour_observe(&behaviour, words, dwell, exit)
            count += 1
        }
        let weights = withUnsafeBytes(of: behaviour.weights) { Array($0.bindMemory(to: Double.self)) }
        let expectedWeights = behaviourCases["weights"] as! [Any]
        precondition(weights.indices.allSatisfy { near(expectedWeights[$0], weights[$0]) }, "Learned weights")

        for step in root["ability"] as! [[String: Any]] {
            let rank = Int32(step["rank"] as! Int)
            let next = bp_ability_step(number(step["ability"]), rank, number(step["trust"]), flag(step["lookedUp"]))
            precondition(near(step["next"], next), "Ability step")
            precondition(near(step["prior"], bp_prior(bp_starting_ability(), rank)), "Prior")
            count += 1
        }
        for step in root["required"] as! [[String: Any]] {
            precondition(near(step["required"], bp_required_evidence(number(step["prior"]))), "Required evidence")
            count += 1
        }
        var calibration = bp_calibration()
        bp_calibration_init(&calibration)
        for step in root["calibration"] as! [[String: Any]] {
            bp_calibration_add(&calibration, flag(step["lookedUp"]), number(step["trust"]))
            if step["update"] as! Bool { bp_calibration_update(&calibration) }
            precondition(near(step["margin"], calibration.margin), "Calibration margin")
            count += 1
        }
        print("Passed \(count) learner model C port checks.")
    }
}
