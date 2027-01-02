using System;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace SnagCrestSdk
{
    public sealed partial class SnagCrest
    {
        static readonly Type EventSystemType = Type.GetType("UnityEngine.EventSystems.EventSystem, UnityEngine.UI");

        string what = "", how = "", expected = "", message = "";
        bool includeShot = true, showSent, held;
        Vector2 scroll;
        float savedTimeScale;
        CursorLockMode savedLock;
        bool savedCursor;
        Behaviour gameEvents;
        GUIStyle wrap, area, title;

        void ResetForm()
        {
            what = how = expected = message = "";
            includeShot = true;
            showSent = false;
            scroll = Vector2.zero;
            ClearSteps();
        }

        string Note()
        {
            var note = "";
            if (what.Trim().Length > 0) note += "What happened: " + what.Trim() + "\n";
            if (how.Trim().Length > 0) note += "Steps to reproduce: " + how.Trim() + "\n";
            if (expected.Trim().Length > 0) note += "Expected: " + expected.Trim();
            note = note.Trim();
            return note.Length > 1000 ? note.Substring(0, 1000) : note;
        }

        // Pauses the game, frees the cursor and stops uGUI clicks reaching the game.
        void ShowWindow()
        {
            if (held) return;
            held = true;
            savedTimeScale = Time.timeScale;
            savedLock = Cursor.lockState;
            savedCursor = Cursor.visible;
            if (pauseWhileOpen) Time.timeScale = 0;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            gameEvents = EventSystemType?.GetProperty("current")?.GetValue(null) as Behaviour;
            if (gameEvents != null) gameEvents.enabled = false;
        }

        void ReleaseGame()
        {
            if (!held) return;
            held = false;
            if (pauseWhileOpen) Time.timeScale = savedTimeScale;
            Cursor.lockState = savedLock;
            Cursor.visible = savedCursor;
            if (gameEvents != null) gameEvents.enabled = true;
        }

        void Hide()
        {
            if (state == State.Hidden) return;
            state = State.Hidden;
            StopAllCoroutines();
            ReleaseGame();
            ClearSteps();
            if (shot != null) Destroy(shot);
            if (screen != null) Destroy(screen);
            Closed?.Invoke();
        }

        void OnGUI()
        {
            var e = Event.current;
            var scale = Mathf.Max(1f, Screen.height / 720f);
            var bar = new Rect(8, 8, 330, 62);

            // The only key ever looked at is the hotkey. Nothing typed is recorded.
            if (e.type == EventType.KeyDown && e.keyCode == hotkey && hotkey != KeyCode.None)
            {
                if (state == State.Hidden) Open();
                else if (state == State.Recording) FinishSteps();
                else Close();
                e.Use();
                return;
            }
            // rawType: still a click even if another script's OnGUI button already used it.
            if (state == State.Recording && e.rawType == EventType.MouseDown && e.button < 2
                && Time.realtimeSinceStartup - lastClick > 0.25f && !bar.Contains(e.mousePosition / scale))
            {
                lastClick = Time.realtimeSinceStartup;
                click = new Vector2(e.mousePosition.x, Screen.height - e.mousePosition.y);
            }
            if (state == State.Hidden || state == State.Opening) return;

            if (wrap == null)
            {
                wrap = new GUIStyle(GUI.skin.label) { wordWrap = true };
                area = new GUIStyle(GUI.skin.textArea) { wordWrap = true };
                title = new GUIStyle(wrap) { fontSize = 18, fontStyle = FontStyle.Bold };
            }
            var previous = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            GUI.depth = -1000;

            if (state == State.Recording)
            {
                GUILayout.BeginArea(bar, GUI.skin.box);
                GUILayout.Label("● Recording steps " + steps.Count + "/" + maxSteps + "  (" + hotkey + " = done)");
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Done")) FinishSteps();
                if (GUILayout.Button("Cancel")) Hide();
                GUILayout.EndHorizontal();
                GUILayout.EndArea();
            }
            else
            {
                float w = Mathf.Min(520, Screen.width / scale - 16), h = Mathf.Min(640, Screen.height / scale - 16);
                var box = new Rect((Screen.width / scale - w) / 2, (Screen.height / scale - h) / 2, w, h);
                GUI.Box(box, GUIContent.none);
                GUI.Box(box, GUIContent.none); // drawn twice: the default skin is see-through
                GUILayout.BeginArea(new Rect(box.x + 14, box.y + 10, w - 28, h - 20));
                scroll = GUILayout.BeginScrollView(scroll);
                DrawPage();
                GUILayout.EndScrollView();
                GUILayout.EndArea();
            }
            GUI.matrix = previous;
        }

        void DrawPage()
        {
            GUILayout.Label("Report a bug", title);
            if (state == State.Choice)
            {
                GUILayout.Label("Can you make the problem happen again?", wrap);
                if (GUILayout.Button("Show the steps\nRepeat what you did. Each click saves a screenshot.", GUILayout.Height(48))) StartSteps();
                if (GUILayout.Button("Send without steps", GUILayout.Height(36))) { Freeze(); state = State.Form; }
                if (GUILayout.Button("Cancel")) Hide();
            }
            else if (state == State.Form || state == State.Review)
            {
                if (state == State.Review) DrawSteps();
                else if (shot != null)
                {
                    includeShot = GUILayout.Toggle(includeShot, " Include this screenshot");
                    if (includeShot) Preview(shot, 180);
                }
                what = Field("What happened? (optional)", what);
                how = Field("Steps to reproduce (optional)", how);
                expected = Field("What did you expect? (optional)", expected);
                showSent = GUILayout.Toggle(showSent, " Show everything that is sent");
                if (showSent) DrawSent();
                GUILayout.Label("Sent to this game's developers through SnagCrest: your answers, any screenshots above, the game's recent log and last error, device details, the build number and a random ID for this computer."
                    + (TicketProvider == null ? "" : " The developer's server may also attach your player name and ID."), wrap);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Send report", GUILayout.Height(32))) Send();
                if (GUILayout.Button("Cancel", GUILayout.Height(32))) Hide();
                GUILayout.EndHorizontal();
                if (client.SavedCount > 0)
                {
                    GUILayout.Label(client.SavedCount + " unsent report(s) saved on this computer. They are sent when a connection is available.", wrap);
                    if (GUILayout.Button("Delete unsent reports")) client.DeleteSaved();
                }
            }
            else if (state == State.Sending) GUILayout.Label("Sending…", wrap);
            else
            {
                GUILayout.Label(message, wrap);
                if (GUILayout.Button("Close")) Hide();
            }
        }

        string Field(string label, string value)
        {
            GUILayout.Label(label, wrap);
            return GUILayout.TextArea(value, 360, area, GUILayout.MinHeight(40));
        }

        static void Preview(Texture2D tex, float height) =>
            GUILayout.Label(tex, GUILayout.Height(height), GUILayout.MaxWidth(height * tex.width / tex.height));

        void DrawSteps()
        {
            GUILayout.Label(steps.Count == 0 ? "No steps: no screenshots will be sent." : "Check each screenshot. Delete any you don't want to send.", wrap);
            for (var i = 0; i < steps.Count; i++)
            {
                Preview(steps[i].Image, 150);
                GUILayout.BeginHorizontal();
                GUILayout.Label((i + 1) + ".", GUILayout.Width(24));
                steps[i].Caption = GUILayout.TextField(steps[i].Caption, 200);
                var remove = GUILayout.Button("Delete", GUILayout.Width(60));
                GUILayout.EndHorizontal();
                // Change the list outside the layout pass that drew it.
                if (remove) { Destroy(steps[i].Image); steps.RemoveAt(i); GUIUtility.ExitGUI(); }
            }
            if (GUILayout.Button("Record again")) StartSteps();
        }

        void DrawSent()
        {
            GUILayout.Label("Build: " + Build, wrap);
            foreach (var pair in sentEnv) GUILayout.Label(pair.Key + ": " + pair.Value, wrap);
            if (sentError != null) GUILayout.Label("Last error: " + sentError["message"] + "\n" + sentError["stack"], wrap);
            GUILayout.Label("Game log:", wrap);
            foreach (var line in sentLines) GUILayout.Label("[" + line["level"] + "] " + line["msg"], wrap);
        }
    }
}
