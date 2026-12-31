# Progress

Version 0.3.4, made on the branch `local-model-trial` from version 0.3.3.

## Done
- Service addresses keep their query string (`3f4b6b9`).
- Live previews keep running when the computer's clock changes (`f010d46`).
- Model thinking is turned off, with one retry for services that reject the
  setting (`a0d61d5`).
- The model loads on Start and Test and stays loaded in a session (`5a153a6`).
- Live previews and the paragraph limit work for Chinese and Japanese
  (`e370cdc`).
- Ollama is used through its own `/api/chat` with `think: false` (`b10e7b3`).
- Fewer live translations: after 4 changes or a 2 second pause, like
  LiveCaptionsTranslator. Measured with the same 36 seconds of speech on
  qwen3.5:9b: 22 requests instead of 48, model busy 19% instead of 37%.

- The preload writes one token, so it ends when the model is really ready.
  Seen on the laptop: the first requests after a restart stalled about 17 s.

- Live previews wait for the first preload, like finished sentences (`1566780`).

- View choice (asked for by a user): Both, Original only, Translation only.
  Original only sends nothing for translation, loads no model and starts
  without a translation service. The choice is saved (`47003d8`, `894b82e` and
  the commit after it).

- The Get started page offers captions without translation, and the README
  explains the three views (`e74701d` and the two commits after it). The pages
  were checked as pictures drawn from the real views.

- Speech without a full stop or pause is cut into parts once more than 40 words
  are pending (`f1b034c`): at a sentence end or comma if there is one, and
  never in the newest 8 words. In a simulated two-minute monologue the first
  text is finished after 13 s instead of 121 s, preview text drops from 113,622
  to 14,587 characters, and words that scroll off the screen are no longer lost.

All 1,257 non-RealSystem tests pass.

## Next
- Release 0.3.4: build the setup file with `src/Installer/build.ps1` (needs Inno
  Setup 7) and publish it on GitHub. Test copy 6 worked with real captions on
  the laptop.
- The limit counts words between spaces, so Chinese and Japanese text without
  spaces is still not split. Check how Live Captions writes it first.
- Tip next to the language choice: pick the variant that fits the accent.
- Compare GPU use on the desktop with test copy 6.

## Open questions
- The first test on the desktop peaked at 79% GPU, against 10% for
  LiveCaptionsTranslator. The replay explains only about a factor of two.
  Suspected, not confirmed: Ollama there rejected `reasoning_effort`, so the
  model kept thinking. Needed from the desktop: the service selected in
  LiveCaptionsTranslator, which copy was tested, `ollama --version` and
  `ollama ps`.
