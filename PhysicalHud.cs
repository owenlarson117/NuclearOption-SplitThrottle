using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NuclearOption.PhysicalHUD;
using TMPro;
using UnityEngine;

// UNTESTED: builds against the game, but has not been flown in game yet.
//
// 3D HUD counterpart of ThrottleGaugePatch in Plugin.cs (the game's PhysicalThrottleGauge).
//  - Twin-engine + DualGauges: the gauge is cloned as a child of the original, and each copy reads its
//    own private ControlInputs fed from one engine.
//  - Otherwise: one gauge shows the combined throttle, with an "L xx%  R xx%" line above its reading.
// The gauge draws itself with meshes around throttleReadingPivot, so scaling or mirroring about that
// pivot keeps both arcs concentric. Units are HUD units; the HUD is drawn about 100 units away.
internal static class PhysicalGaugeSplit
{
    const string READOUT_NAME = "SplitThrottle_LR3D";
    const string CLONE_NAME = "SplitThrottle_SecondGauge3D";
    const string AB_LONG = "AFTERBURNER";

    static FieldInfo f_inputs, f_aircraft, f_reading, f_label, f_pivot, f_prev, f_textPrev, f_mode,
        f_gradient, f_regions, f_scaler, f_authored, f_rName, f_rShowName, f_rShowPct, f_rStart, f_rEnd;

    struct Region { public string name; public bool showName, showPct; public float start, end; }

    class GaugeState
    {
        public PhysicalThrottleGauge clone;
        public string layout;                 // layout the clone was built for
        public float scale = float.NaN;       // scale currently applied to the clone
        public ControlInputs mainInputs = new ControlInputs();
        public ControlInputs cloneInputs = new ControlInputs();
        public string labelText;              // the gauge's own label, before "L "/"R "
        public Region[] regions;
        public TextMeshPro readout;
        public bool dual;
    }

    static readonly Dictionary<PhysicalThrottleGauge, GaugeState> states = new Dictionary<PhysicalThrottleGauge, GaugeState>();
    static readonly HashSet<PhysicalThrottleGauge> clones = new HashSet<PhysicalThrottleGauge>();
    static bool driving;     // re-entry guard while we refresh the clone
    static bool loggedError;

    static void LogOnce(string where, Exception e)
    {
        if (loggedError) return;
        loggedError = true;
        Plugin.Log?.LogError($"3D HUD {where} failed (logged once): {e}");
    }

    static FieldInfo Need(Type t, string name) =>
        AccessTools.Field(t, name) ?? throw new MissingFieldException(t.FullName, name);

    // Runs before Harmony patches the gauge. If a game update renamed something, only the 3D part is
    // skipped and the rest of the mod still loads.
    static bool Bind()
    {
        if (f_rEnd != null) return true;
        try
        {
            var g = typeof(PhysicalThrottleGauge);
            f_inputs = Need(g, "inputs");
            f_aircraft = Need(g, "aircraft");
            f_reading = Need(g, "throttleReading");
            f_label = Need(g, "throttleLabel");
            f_pivot = Need(g, "throttleReadingPivot");
            f_prev = Need(g, "throttlePrev");
            f_textPrev = Need(g, "textThrottlePrev");
            f_mode = Need(g, "lastTextMode");
            f_gradient = Need(g, "greenToOrangeGradient");
            f_regions = Need(g, "throttleRegions");
            f_scaler = Need(typeof(PhysicalHUDApp), "textScaler");
            f_authored = Need(f_scaler.FieldType, "authoredSizes");
            var r = f_regions.FieldType.GetElementType();
            f_rName = Need(r, "name");
            f_rShowName = Need(r, "showName");
            f_rShowPct = Need(r, "showPercent");
            f_rStart = Need(r, "start");
            f_rEnd = Need(r, "end");
            return true;
        }
        catch (Exception e) { LogOnce("setup", e); return false; }
    }

    [HarmonyPatch(typeof(PhysicalThrottleGauge), "Refresh")]
    static class RefreshPatch
    {
        static bool Prepare() => Bind();

        static void Prefix(PhysicalThrottleGauge __instance)
        {
            if (driving || clones.Contains(__instance)) return; // clone is driven from the original's postfix
            try { BeforeRefresh(__instance); }
            catch (Exception e) { LogOnce("prefix", e); }
        }

        static void Postfix(PhysicalThrottleGauge __instance)
        {
            if (driving || clones.Contains(__instance)) return;
            try { AfterRefresh(__instance); }
            catch (Exception e) { LogOnce("postfix", e); }
        }
    }

    // The HUD manager only knows the original, so pass settings changes (text size, gauges on/off) on.
    [HarmonyPatch(typeof(PhysicalThrottleGauge), "RefreshSettings")]
    static class RefreshSettingsPatch
    {
        static bool Prepare() => Bind();

        static void Postfix(PhysicalThrottleGauge __instance)
        {
            if (clones.Contains(__instance)) return;
            try
            {
                if (states.TryGetValue(__instance, out var st) && st.clone != null) st.clone.RefreshSettings();
            }
            catch (Exception e) { LogOnce("settings", e); }
        }
    }

    static GaugeState State(PhysicalThrottleGauge g)
    {
        if (states.TryGetValue(g, out var st)) return st;

        // New gauge (new aircraft): forget gauges the game has destroyed since.
        var dead = new List<PhysicalThrottleGauge>();
        foreach (var k in states.Keys) if (k == null) dead.Add(k);
        foreach (var k in dead) states.Remove(k);
        clones.RemoveWhere(c => c == null);

        st = new GaugeState { regions = ReadRegions(g) };
        states[g] = st;
        return st;
    }

    static void BeforeRefresh(PhysicalThrottleGauge g)
    {
        var st = State(g);
        var ac = f_aircraft.GetValue(g) as Aircraft;
        bool active = Plugin.cfgEnabled.Value && Plugin.cfgHud3D.Value && Plugin.splitActive
                      && ac != null && ac == Plugin.GetLocalAircraft();

        if (active && Plugin.cfgDualGauges.Value && Plugin.LocalIsTwin(ac))
        {
            string layout = Plugin.cfgDualLayout.Value;
            bool mirror = layout != "Outer";
            if (!st.dual || st.clone == null || st.layout != layout) EnterDual(g, ac, st, layout, mirror);
            ApplyLayout(g, st, mirror);

            // Mirror: original (right side of HUD) = right engine, mirrored clone = left.
            // Outer:  original (inner arc) = left engine, outer clone = right.
            st.mainInputs.throttle = mirror ? Plugin.rightThrottle : Plugin.leftThrottle;
            st.cloneInputs.throttle = mirror ? Plugin.leftThrottle : Plugin.rightThrottle;
            // Checked every frame because the gauge's Initialize puts the aircraft's inputs back.
            if (f_inputs.GetValue(g) != st.mainInputs) f_inputs.SetValue(g, st.mainInputs);
            if (f_inputs.GetValue(st.clone) != st.cloneInputs) f_inputs.SetValue(st.clone, st.cloneInputs);
            return;
        }

        if (st.dual) LeaveDual(g, ac, st);
        if (active && f_inputs.GetValue(g) is ControlInputs inputs)
            inputs.throttle = (Plugin.leftThrottle + Plugin.rightThrottle) * 0.5f;
    }

    static void AfterRefresh(PhysicalThrottleGauge g)
    {
        var st = State(g);
        if (st.dual && st.clone != null)
        {
            // The clone stays in `clones`, so our patches skip it and only the game's own Refresh
            // (plus other mods' patches) runs on it.
            driving = true;
            try { st.clone.Refresh(); } finally { driving = false; }
            ShortenAfterburner(g, st);
            ShortenAfterburner(st.clone, st);
        }
        UpdateReadout(g, st);
    }

    static void EnterDual(PhysicalThrottleGauge g, Aircraft ac, GaugeState st, string layout, bool mirror)
    {
        var label = (TextMeshPro)f_label.GetValue(g);
        if (st.labelText == null) st.labelText = label.text;
        if (st.clone == null || st.layout != layout) CreateClone(g, ac, st, mirror);
        st.layout = layout;
        st.clone.gameObject.SetActive(true);
        label.text = (mirror ? "R " : "L ") + st.labelText;
        ((TextMeshPro)f_label.GetValue(st.clone)).text = (mirror ? "L " : "R ") + st.labelText;
        ForceRedraw(g);
        ForceRedraw(st.clone);
        st.dual = true;
    }

    // Give the gauge back the aircraft's real inputs and its own label.
    static void LeaveDual(PhysicalThrottleGauge g, Aircraft ac, GaugeState st)
    {
        st.dual = false;
        if (st.clone != null) st.clone.gameObject.SetActive(false);
        if (ac != null) f_inputs.SetValue(g, ac.GetInputs());
        ((TextMeshPro)f_label.GetValue(g)).text = st.labelText;
        ForceRedraw(g);
    }

    static void CreateClone(PhysicalThrottleGauge g, Aircraft ac, GaugeState st, bool mirror)
    {
        if (st.clone != null)
        {
            clones.Remove(st.clone);
            st.clone.transform.SetParent(null, false); // or it would be copied into the new clone
            UnityEngine.Object.Destroy(st.clone.gameObject);
            st.clone = null;
        }

        // Child of the original, so it follows the gauge wherever the HUD moves it.
        var go = UnityEngine.Object.Instantiate(g.gameObject, g.transform, false);
        go.name = CLONE_NAME;
        var clone = go.GetComponent<PhysicalThrottleGauge>();
        clones.Add(clone);

        // Our own readout may have been copied along with the gauge.
        foreach (var t in go.GetComponentsInChildren<Transform>(true))
            if (t != null && t.name == READOUT_NAME) UnityEngine.Object.DestroyImmediate(t.gameObject);

        // The clone records its text sizes on first use. Start it from the unscaled sizes, or the
        // player's HUD text scale would be applied twice.
        if (f_authored.GetValue(f_scaler.GetValue(g)) is Dictionary<TMP_Text, float> authored)
            foreach (var f in new[] { f_reading, f_label })
                if (authored.TryGetValue((TMP_Text)f.GetValue(g), out float size))
                    ((TMP_Text)f.GetValue(clone)).fontSize = size;

        if (mirror)
        {
            FlipText((TextMeshPro)f_reading.GetValue(clone));
            FlipText((TextMeshPro)f_label.GetValue(clone));
        }

        clone.Initialize(ac); // aircraft, theme, text size, visibility
        st.clone = clone;
        st.scale = float.NaN;
    }

    // A mirrored parent draws text backwards. Flip it back inside the same box, and swap left/right
    // alignment so it still starts next to the pointer.
    static void FlipText(TextMeshPro t)
    {
        var rt = t.rectTransform;
        var s = rt.localScale;
        rt.localScale = new Vector3(-s.x, s.y, s.z);
        rt.pivot = new Vector2(1f - rt.pivot.x, rt.pivot.y);
        if (t.horizontalAlignment == HorizontalAlignmentOptions.Left) t.horizontalAlignment = HorizontalAlignmentOptions.Right;
        else if (t.horizontalAlignment == HorizontalAlignmentOptions.Right) t.horizontalAlignment = HorizontalAlignmentOptions.Left;
    }

    // Scale the clone about the arc's centre. Re-run when OuterGaugeScale3D changes so it can be tuned live.
    static void ApplyLayout(PhysicalThrottleGauge g, GaugeState st, bool mirror)
    {
        float scale = mirror ? 1f : Plugin.cfgOuterScale3D.Value;
        if (st.scale == scale) return;
        st.scale = scale;

        var s = new Vector3(mirror ? -1f : scale, scale, 1f);
        Vector3 centre = g.transform.InverseTransformPoint(((Transform)f_pivot.GetValue(g)).position);
        var t = st.clone.transform;
        t.localRotation = Quaternion.identity;
        t.localScale = s;
        t.localPosition = centre - Vector3.Scale(centre, s);
    }

    static void ForceRedraw(PhysicalThrottleGauge g)
    {
        f_prev.SetValue(g, -1f);
        f_textPrev.SetValue(g, -1f);
        f_mode.SetValue(g, int.MinValue);
    }

    // "AFTERBURNER 50%" on the inner gauge would run through the outer arc.
    static void ShortenAfterburner(PhysicalThrottleGauge g, GaugeState st)
    {
        int mode = (int)f_mode.GetValue(g); // region index, or -2 for the gauge's built-in afterburner text
        bool ab = mode == -2 || (mode >= 0 && mode < st.regions.Length && st.regions[mode].name.StartsWith(AB_LONG));
        if (!ab) return;
        var reading = (TextMeshPro)f_reading.GetValue(g);
        string text = reading.text;
        if (text.StartsWith(AB_LONG)) reading.text = "AB" + text.Substring(AB_LONG.Length);
    }

    static void UpdateReadout(PhysicalThrottleGauge g, GaugeState st)
    {
        var reading = (TextMeshPro)f_reading.GetValue(g);
        bool want = !st.dual && Plugin.cfgEnabled.Value && Plugin.cfgHud3D.Value && Plugin.splitActive
                    && Plugin.cfgHudReadout.Value && reading.enabled
                    && f_aircraft.GetValue(g) is Aircraft ac && ac != null && ac == Plugin.GetLocalAircraft();
        if (!want)
        {
            if (st.readout != null && st.readout.gameObject.activeSelf) st.readout.gameObject.SetActive(false);
            return;
        }
        if (st.readout == null) st.readout = CreateReadout(reading);
        if (!st.readout.gameObject.activeSelf) st.readout.gameObject.SetActive(true);

        // Same parent as the reading, so it slides along the arc with it. It sits above because the
        // pointer line is below. A TextMeshPro font size of 10 is 1 unit tall.
        st.readout.fontSize = reading.fontSize * 0.8f;
        st.readout.rectTransform.localPosition = reading.rectTransform.localPosition
            + new Vector3(0f, reading.fontSize * 0.1f * 1.1f, 0f);

        var grad = f_gradient.GetValue(g) as Gradient;
        string text = Part("L", Plugin.leftThrottle, grad, st.regions) + "  " + Part("R", Plugin.rightThrottle, grad, st.regions);
        if (st.readout.text != text) st.readout.text = text;
    }

    static TextMeshPro CreateReadout(TextMeshPro template)
    {
        var go = UnityEngine.Object.Instantiate(template.gameObject, template.transform.parent, false);
        go.name = READOUT_NAME;
        var t = go.GetComponent<TextMeshPro>();
        t.richText = true;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.overflowMode = TextOverflowModes.Overflow;
        t.color = Color.white;
        return t;
    }

    static Region[] ReadRegions(PhysicalThrottleGauge g)
    {
        if (!(f_regions.GetValue(g) is Array a)) return new Region[0];
        var regions = new Region[a.Length];
        for (int i = 0; i < regions.Length; i++)
        {
            object r = a.GetValue(i);
            regions[i] = new Region
            {
                name = (string)f_rName.GetValue(r) ?? "",
                showName = (bool)f_rShowName.GetValue(r),
                showPct = (bool)f_rShowPct.GetValue(r),
                start = (float)f_rStart.GetValue(r),
                end = (float)f_rEnd.GetValue(r)
            };
        }
        return regions;
    }

    // Same wording as the gauge: inside a throttle region show its name and/or percent within it.
    static string Part(string side, float v, Gradient g, Region[] regions)
    {
        string txt = $"{v * 100f:0}%";
        foreach (var r in regions)
        {
            if (v < r.start || v > r.end) continue;
            string t = r.showName ? r.name.Trim().Replace(AB_LONG, "AB") : "";
            if (r.showPct)
            {
                float pct = r.end > r.start ? (v - r.start) / (r.end - r.start) : 1f;
                t += (t.Length > 0 ? " " : "") + $"{pct * 100f:0}%";
            }
            if (t.Length > 0) txt = t;
        }
        Color c = g != null ? g.Evaluate(v) : Color.green;
        return $"<color=#{ColorUtility.ToHtmlStringRGB(c)}>{side} {txt}</color>";
    }
}
