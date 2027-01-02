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

## Attested reports (optional)
A report is marked **Attested** when your own server vouches for the player. Without this, reports work as described above.

The player uses your report button (or F8) and presses Send. The SDK asks your game for a ticket, your game asks **your server**, your server calls SnagCrest's `POST /ingest/v1/tickets` with your secret report key, and the SDK sends the ticket along with the report.

1. In the dashboard, open your game's **Attested reports** panel and choose **Create report key**. The `sc_sec_...` key goes on your server only. Never put it in the game or in this package.
2. Add the endpoint to your server. [`SampleBackend~/server.mjs`](SampleBackend~/server.mjs) is a small Node example with no dependencies. **Replace `playerFromLogin` with your own login check**, and list the builds you ship in `ALLOWED_BUILDS`.
3. Give the SDK a way to get a ticket, for example:

```csharp
using System;
using System.Text;
using System.Threading.Tasks;
using SnagCrestSdk;
using UnityEngine;
using UnityEngine.Networking;

public class SnagCrestTickets : MonoBehaviour
{
    public string ticketUrl = "https://your-server.example/snagcrest-ticket";
    public string sessionToken; // your game's own login for this player

    [Serializable] class Request { public string install_id, build_id; }
    [Serializable] class Reply { public string ticket = null; }

    void Start()
    {
        SnagCrest.Instance.TicketProvider = GetTicket;
        SnagCrest.Instance.Sent += (reportId, attested) => Debug.Log("Report sent. Attested: " + attested);
    }

    async Task<string> GetTicket(string installId, string buildId)
    {
        var json = JsonUtility.ToJson(new Request { install_id = installId, build_id = buildId });
        using (var www = new UnityWebRequest(ticketUrl, "POST"))
        {
            www.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
            www.downloadHandler = new DownloadHandlerBuffer();
            www.SetRequestHeader("Content-Type", "application/json");
            www.SetRequestHeader("Authorization", "Bearer " + sessionToken);
            www.timeout = 4;
            var sending = www.SendWebRequest();
            while (!sending.isDone) await Task.Yield();
            if (www.result != UnityWebRequest.Result.Success) return null;
            return JsonUtility.FromJson<Reply>(www.downloadHandler.text).ticket;
        }
    }
}
```

To use your own report button, call `SnagCrest.Instance.Open()` from it. Set `hotkey` to None if you don't want F8.

- The ticket is fetched when the player presses Send, once per report, and is never written to disk. A ticket works once and lasts 10 minutes.
- The provider is called on the main thread. The game is usually paused then (`Time.timeScale` is 0), so don't wait with `WaitForSeconds`.
- No ticket within 5 seconds, or a missing, expired or refused one: the report is still sent, just not Attested.
- Reports saved while offline are sent later **without** a ticket. If you turn on "Attested only" in the dashboard, those wait in Unverified.
- A blocked player, or one at their daily limit, sees a message and the report is not sent.
- `Sent` can say `attested: false` for an Attested report if the server's reply was lost and the retry found it already filed.

## What players get
- **Show the steps:** each click saves a screenshot with a short caption (10 at most). They can edit captions and delete steps.
- **Send without steps:** one screenshot, or none.
- "Show everything that is sent" lists the log, error, device details and build ID.

## What is collected
Answers the player types into the report window; screenshots they approve; up to 60 recent log lines and the last error; engine, OS, CPU, GPU, RAM, screen size, language, scene name; build ID; a random install ID. With a ticket, your server may also attach the player's name and ID (the window says so). The user-profile path and account name are removed from logs.

## Typed text
The SDK reads no keys except the hotkey. In screenshots it blacks out uGUI `InputField`, `TMP_InputField` and UI Toolkit text fields. **It cannot detect** IMGUI or custom-drawn text fields, or typed text your game shows elsewhere (a chat log): add `SnagCrestPrivate` to those UI elements (RectTransform only). If your game *logs* what players type, turn off `captureLogs` or stop logging it.

## Offline
An unsent report, including screenshots, is stored in `Application.persistentDataPath/snagcrest` (3 at most, 7 days) and sent later. Players can delete it from the report window.

## Your game's input
Time and uGUI input are paused while the window is open. Code that reads input directly should check `SnagCrest.Instance.IsWindowOpen`.

## Not included
- Proof of a genuine or unmodified copy. Attested means your server vouched for the player, not that the game was checked.
- Native crash capture (a crashed game cannot show a window).
- Consoles, mobile, WebGL.

## What is tested
The network code was run against the real server routes with an in-memory database and fake storage: install ID, session, upload, report, retries, offline queue, and tickets minted by the sample backend. The package and the snippet above compile against Unity 2021.3 reference libraries.

**Not tested:** anything in the Unity Editor or a built player (so not the report window, the `Sent` event or the snippet at run time), IL2CPP, screenshot orientation and colour on each graphics API, masking, both input systems, the live server and real storage.
