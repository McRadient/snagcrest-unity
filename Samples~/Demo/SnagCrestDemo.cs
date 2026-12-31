using SnagCrestSdk;
using UnityEngine;

// Add to an empty GameObject in an empty scene, fill in the public ID, press Play.
public sealed class SnagCrestDemo : MonoBehaviour
{
    public string publicId = "";
    public string buildId = "demo-1";
    int potions = 5;

    void Start()
    {
        if (SnagCrest.Instance != null) return;
        var sdk = gameObject.AddComponent<SnagCrest>();
        sdk.publicId = publicId;
        sdk.buildId = buildId;
        sdk.testReports = true;
    }

    void OnGUI()
    {
        var sdk = SnagCrest.Instance;
        if (sdk == null || sdk.IsWindowOpen) return;
        GUILayout.BeginArea(new Rect(40, 100, 260, 240), GUI.skin.box);
        GUILayout.Label("Demo inventory. Potions: " + potions);
        if (GUILayout.Button("Use a potion")) { potions--; Debug.Log("Used potion, left: " + potions); }
        if (GUILayout.Button("Cause an error")) Debug.LogException(new System.InvalidOperationException("Potion count went negative"));
        if (GUILayout.Button("Report a bug (F8)")) sdk.Open();
        GUILayout.EndArea();
    }
}
