# SnagCrest for Unity (PC)

Players report bugs inside your game. No webview, no account. **Early version: not yet run inside Unity** (see "What is tested").

## Install
Unity 2021.3 or newer. Package Manager → **+** → *Add package from git URL* → `https://github.com/McRadient/snagcrest-unity.git`.

## Set up
1. In the SnagCrest dashboard, turn on reporting for your game and copy its **public ID** (`sc_pub_...`).
2. Register your **build ID**. By default the SDK uses `Application.version`.
3. Add the `SnagCrest` component to an object in your first scene. Paste the public ID.
4. Press Play, then **F8** (or call `SnagCrest.Instance.Open()`).

The game holds only the public ID. Never put a secret in a game.

## What players get
- **Show the steps:** each click saves a screenshot with a short caption (10 at most). They can edit captions and delete steps.
- **Send without steps:** one screenshot, or none.
- "Show everything that is sent" lists the log, error, device details and build ID.

## What is collected
Answers the player types into the report window; screenshots they approve; up to 60 recent log lines and the last error; engine, OS, CPU, GPU, RAM, screen size, language, scene name; build ID; a random install ID. The user-profile path and account name are removed from logs.

## Typed text
The SDK reads no keys except the hotkey. In screenshots it blacks out uGUI `InputField`, `TMP_InputField` and UI Toolkit text fields. **It cannot detect** IMGUI or custom-drawn text fields, or typed text your game shows elsewhere (a chat log): add `SnagCrestPrivate` to those UI elements (RectTransform only). If your game *logs* what players type, turn off `captureLogs` or stop logging it.

## Offline
An unsent report, including screenshots, is stored in `Application.persistentDataPath/snagcrest` (3 at most, 7 days) and sent later. Players can delete it from the report window.

## Your game's input
Time and uGUI input are paused while the window is open. Code that reads input directly should check `SnagCrest.Instance.IsWindowOpen`.

## Not included
- **Attested reports.** The SnagCrest server has no ticket endpoint yet, so there is no ticket code and no ticket-minting sample server. Reports use the install ID lane. A report never proves a genuine copy.
- Native crash capture (a crashed game cannot show a window).
- Consoles, mobile, WebGL.

## What is tested
Tested against the real server routes with an in-memory database and fake storage: install ID, session, upload, report, retries, offline queue. The code compiles against Unity 2021.3 reference libraries. **Not tested:** anything in the Unity Editor or a built player, IL2CPP, screenshot orientation and colour on each graphics API, masking, both input systems, the live server and real storage.
