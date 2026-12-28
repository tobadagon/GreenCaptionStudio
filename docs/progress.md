# Progress

Branch `local-model-trial`, based on version 0.3.3. Local only, not pushed.

## Done
- Service addresses keep their query string (`3f4b6b9`).
- Live previews keep running when the computer's clock changes (`f010d46`).
- Model thinking is turned off, with one retry for services that reject the
  setting (`a0d61d5`).
- The model loads on Start and Test and stays loaded in a session (`5a153a6`).
- Live previews and the paragraph limit work for Chinese and Japanese
  (`e370cdc`).
- Ollama is used through its own `/api/chat` with `think: false` (`b10e7b3`).

## In progress
- Fewer live translations: after 4 changes or a 2 second pause, like
  LiveCaptionsTranslator. Written by the local model from `.agent/task.md`;
  its result is uncommitted until it has been reviewed and tested.

## Next
1. Review, test and commit the timing change.
2. Repeat the one-minute replay on qwen3.5:9b. Before the change: 74 requests,
   model busy 34% of the time. LiveCaptionsTranslator's rules: 32 and 16%.
3. Make a new test copy for the desktop and compare GPU use there.

## Open questions
- The first test on the desktop peaked at 79% GPU, against 10% for
  LiveCaptionsTranslator. The replay explains only about a factor of two.
  Suspected, not confirmed: Ollama there rejected `reasoning_effort`, so the
  model kept thinking. Needed from the desktop: the service selected in
  LiveCaptionsTranslator, which copy was tested, `ollama --version` and
  `ollama ps`.
- Merge this branch and release 0.3.4?

## Known limits
- Live previews may fail until the model has loaded. Finished sentences wait.
