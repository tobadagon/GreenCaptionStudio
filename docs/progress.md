# Progress

Branch `local-model-trial`, based on version 0.3.3. Local only, not pushed.

## Done
- Service addresses keep their query string (`3f4b6b9`).
- Live previews keep running when the computer's clock changes (`f010d46`).
- Model thinking is turned off, with one retry for services that reject the
  setting (`a0d61d5`).
- The model loads on Start and Test and stays loaded in a session (`5a153a6`).
- Live previews and the paragraph limit work for Chinese and Japanese.

All 1,164 non-RealSystem tests pass.

## Not checked yet
- The fixes in the running app: only tests and direct requests to Ollama so far.
- GPU use during a real session. If it is still high, space the live previews
  further apart (now at least 700 ms, set in `CaptionSessionFactory`).

## Known limits
- Live previews may fail until the model has loaded. Finished sentences wait.

## Questions for the owner
- Make a test build for the desktop?
- Merge this branch and release a new version?
