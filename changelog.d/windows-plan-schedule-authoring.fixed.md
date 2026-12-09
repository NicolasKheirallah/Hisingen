- **Windows schedule authoring follows the car's write flags.** Only supported kinds are offered,
  an existing schedule keeps its kind, queued C3/gRPC timer writes stay visible until the car
  reports them, and daylight-saving validation checks the schedule's next actual occurrence.
