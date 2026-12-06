# Independent Oopz backend implementation plan

Goal: replace the Oopz WebView with in-process HTTP/WebSocket login, directory and exact-ID text delivery, then verify help before playback/sharing.

Architecture: port only the necessary MIT Ooptra protocol components to .NET 10. Bundle its login/signing compatibility data with attribution. No Python runtime, OneBot bridge, local HTTP server, or dependency on a deployed Ooptra. Media sites retain WebView2. Desktop Oopz remains responsible for screen/audio publishing.

Authorization: user explicitly confirmed SDK signing material may be built in after the automatic review requested confirmation. Use only the authorized account and exact configured area/channel. Keep passwords in Windows Credential Manager; encrypt session tokens locally. Never print credentials, tokens or signing material.

- [x] Verify standalone upstream SDK login, directory, real homepage help command/reply and history receipt.
- [x] Implement and test signed HTTP login/send, binary/text WS frames, heartbeat, bounded reconnect, exact-ID scope and deduplication.
- [x] Integrate the backend with login dialog, directory selectors, startup/session persistence and command dispatcher. Remove Oopz webpage entrypoints.
- [x] Build and verify the integrated executable with the authorized existing account; help must return to the real homepage.
- [x] Only after help passes, test a real request through playback, voice-room entry and window/audio sharing.
- [x] Document actual validation results and limitations. No release before required live checks pass.

Verification uses generated test RSA keys and fake HTTP responses for offline checks, plus an explicitly invoked live probe with no credential arguments or logging. Authentication failure must stop rather than retry passwords forever; transient network failures may reconnect. Changing accounts resets directory and inbox. A successful send requires a real server message ID; uncertain delivery must never be retried automatically.
