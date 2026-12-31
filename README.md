# Green Caption Studio (GCS)

A Windows 11 desktop app that shows live captions and their translation for a conversation between
two languages, for example English and Spanish. It was made for phone interpreting: both languages are listened to at the
same time, and every sentence appears with its translation in one conversation.

### [⬇ Download for Windows 11](../../releases/latest)

On that page, click the file that ends in `.exe`. It is free. The steps are under [Install](#install).

![The app captions and translates a call between an English and a Spanish speaker](pictures/live-captions.gif)

*The call is made up. The captions and translations are real and not sped up.*

## What it does

- Listens to two languages at the same time. You choose them on the main screen.
- Picks the language of each sentence for English, Spanish, Portuguese, French, German, Italian and
  Danish. For Chinese, Japanese and Korean you choose the speaker yourself.
- Shows the translation while the sentence is still being spoken.
- Three views: **Both**, **Original only** and **Translation only**, with copy buttons. The app remembers
  your choice.
- **Original only** works as plain live captions: nothing is sent for translation, and no translation
  service is needed.
- A small "captions only" window that stays on top of other windows.
- Settings show what the computer needs, with buttons to install it or to open the right page.

![The small captions window on top of another program](pictures/small-window.png)

The conversation is not saved. Copy what you need before you close the app.

## Install

You need Windows 11, version 22H2 or later. To check, press the Windows key, type `winver` and press
Enter.

1. Download `GreenCaptionStudio-Setup` from the [Releases](../../releases) page and run it. It needs no
   administrator rights. The file is not signed, so Windows may show a warning after a
   download: choose **More info**, then **Run anyway**.
2. Press **Windows + Ctrl + L** once to open Windows Live Captions. Accept what Windows asks, set it to
   the first language you want to use, and close it.
3. Open Green Caption Studio. The **Get started** page shows what is missing:
   - **Speech languages:** the button opens the Windows language settings. Add the language, open its
     language options and download *Enhanced speech recognition*.
   - **Sandboxie-Plus:** press **Install** and allow it when Windows asks. The app then sets up its own
     sandbox. If it cannot, it says so; see *If something does not work* below. Windows runs only one Live Captions at a time; the sandbox makes the second one possible.
4. Choose the translation. **Use free Google Translation** sets up both directions with one click. For
   another service press **Other services…**, fill in **both** cards, one for each direction, press
   **Test**, then **Save**. If you only want to read what is said, press **Captions without
   translation**.
5. Press **Go to the captions**, then **Start**.

To update the app later, open **Settings** and press **Check for updates**.

## Translation services

| Service | What to enter |
|---|---|
| Google, free | Nothing. It is not an official service and can stop working at any time. |
| Google Cloud Translation | Your own API key |
| [Ollama](https://ollama.com), on your computer | Address `http://127.0.0.1:11434/v1` and the model name exactly as `ollama list` shows it |
| LM Studio, on your computer | Address `http://localhost:1234/v1` and the model name |
| Another OpenAI-compatible service | Its address, model name and API key |

## If something does not work

- **"The model or address was not found":** check that the address ends with `/v1` and that the model
  name is exact, including the part after the colon.
- **Start is grey:** a chosen language is not installed in Windows yet. Settings shows which one.
- **The sandbox could not be set up:** open Sandboxie-Plus once from the Start menu, go through its
  setup, then press **Set up for me** in the app.
- **No captions:** close other programs that use Windows Live Captions.

Something else? Tell us on the [Issues](../../issues) page: what you did, what you saw, and the version
shown in Settings. Issues are public, so never include names, conversation text or API keys.

Sandboxie-Plus is a separate program with its own licence. Check its terms before you use it for
business.

## Privacy

Live Captions turns the sound into text on your computer. The text is then sent to the
translation service that you choose. With an online service, the words of the conversation leave
your computer. Check that this is allowed before you use it for confidential calls. In the
**Original only** view nothing is sent for translation. API keys are
stored encrypted for your Windows user. The app looks for a new version on GitHub only when you press
**Check for updates**.

## Build

With the .NET 10 SDK:

```powershell
dotnet build CaptionStudio.slnx
dotnet test CaptionStudio.slnx
dotnet run --project src/CaptionStudio.App
```

The app uses no NuGet packages. Only the tests do.

## Status

Early version. Live tests so far were made with English and Spanish, and very long calls have not been
tested yet. Not made by or connected with Microsoft, Google or
Sandboxie-Plus.

## Support

If the app helps you, you can [buy me a coffee](https://buymeacoffee.com/tobadagon).

## Licence

MIT, see [LICENSE](LICENSE). Windows Live Captions, Sandboxie-Plus and the translation services have
their own terms.
