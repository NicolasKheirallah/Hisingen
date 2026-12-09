- **Windows Polestar reads now treat a 403 like a refused session instead of a fatal answer.** A
  forbidden telemetry or discovery response renews the read grant once and replays the request,
  and a second refusal reports the real HTTP status instead of hiding the session problem.
