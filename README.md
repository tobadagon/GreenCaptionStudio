# Green Caption Studio (GCS)

A Windows 11 desktop app that shows live captions and their translation for a conversation in
English and Spanish. It was made for phone interpreting: both languages are listened to at the
same time, and every sentence appears with its translation in one conversation.

## What it does

- Listens to English and Spanish at the same time and picks the language of each sentence. You
  can also choose the language yourself.
- Shows the translation while the sentence is still being spoken.
- Original and translation together, with copy buttons. The original can be hidden.
- A small "captions only" window that stays on top of other windows.
- Settings show what the computer needs, with buttons to install it or to open the right page.

The conversation is not saved. Copy what you need before you close the app.

## What it needs

- Windows 11, version 22H2 or later, with Live Captions
- The English (United States) and Spanish (Mexico) speech languages of Live Captions
- [Sandboxie-Plus](https://github.com/sandboxie-plus/Sandboxie) with a sandbox for the Spanish
  captions. It has its own licence; check its terms before you use it for business.
- A translation service: an OpenAI-compatible one (on your computer or online), Google Cloud
  Translation with your own key, or Google without a key. The last one is not an official
  service and can stop working at any time.

## Privacy

Live Captions turns the sound into text on your computer. The text is then sent to the
translation service that you choose. With an online service, the words of the conversation leave
your computer. Check that this is allowed before you use it for confidential calls. API keys are
stored encrypted for your Windows user.

## Build

With the .NET 10 SDK:

```powershell
dotnet build CaptionStudio.slnx
dotnet test CaptionStudio.slnx
dotnet run --project src/CaptionStudio.App
```

The app uses no NuGet packages. Only the tests do.

## Status

Early version, tested on one computer so far. Not made by or connected with Microsoft, Google or
Sandboxie-Plus.
