# Inbooox

Inbooox is a desktop email client for macOS and Windows. It supports IMAP and SMTP, the Gmail API, and a demo account you can try without connecting a mailbox. The app interface is in Italian.

- Organize mail with folders, rules, and spaces.
- Read and compose plain-text and HTML messages, use signatures, and open `.eml` files.
- Manage contacts and calendar events alongside your mail.
- Back up, search, and restore mail using an archive format shared by both platforms.

## Build from source

```bash
git clone https://github.com/dbrunero/Inbooox.git
cd Inbooox
```

### macOS

Use macOS 14 or later and a Swift 6.0 or later toolchain with the macOS SDK. The build script creates an app bundle for local use.

```bash
swift test
./Scripts/build-app.sh
open build/Inbooox.app
```

### Windows

Use the .NET 10 SDK. On Windows, run the WPF app from the repository root with these commands.

```powershell
dotnet test Windows/tests/Inbooox.Core.Tests
dotnet run --project Windows/src/Inbooox.App
```

To build a Windows x64 installer from macOS or Linux, install .NET 10 and NSIS (`brew install makensis` on macOS), then run `./Windows/build-windows.sh`. The script writes the installer to `Windows/dist/`. See the [Windows guide (Italian)](Windows/README.md).

## Try it

Add a demo account from the account settings to explore the app. For a real mailbox, enter your provider's IMAP and SMTP settings. Gmail API access uses a desktop OAuth client that you configure in your own Google Cloud project.

## License

Inbooox is available under the [MIT License](LICENSE).
