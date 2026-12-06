using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ADOFAIPlus
{
    // Values and assets taken from the supplied Unity 2019.3.0f6 depot.
    // Current gameplay, input, colliders and setting actions remain native.
    public static class LegacyAppearance
    {
        private static AssetBundle bundle;
        private static bool attempted, applied;
        private static readonly Dictionary<string, Sprite> sprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private static readonly Dictionary<int, float> hitSizes = new Dictionary<int, float>();
        private static readonly Dictionary<string, Action> undo = new Dictionary<string, Action>();
        private static readonly List<LegacyTile> tiles = new List<LegacyTile>();
        private static Material floorMaterial;
        private static LegacyAppearanceDriver driver;
        private static readonly MaterialPropertyBlock tileProperties = new MaterialPropertyBlock();
        private static readonly int ActiveProperty = Shader.PropertyToID("_Active");
        private static readonly int CommentColor = Shader.PropertyToID("_CommentColor");
        private static readonly int Flash = Shader.PropertyToID("_Flash");
        private static readonly int Shadow = Shader.PropertyToID("_Shadow");
        private static readonly int Alpha = Shader.PropertyToID("_Alpha");

        public static bool Active { get { return Patches.IsClassicFontActive(); } }
        private static void Save(UnityEngine.Object target, string property, Action restore)
        {
            if (target == null) return;
            string key = target.GetInstanceID() + ":" + property;
            if (!undo.ContainsKey(key)) undo.Add(key, restore);
        }
        private static bool Load()
        {
            if (bundle != null) return true;
            if (attempted || Main.ModEntry == null) return false;
            attempted = true;
            try
            {
                string path = Path.Combine(Main.ModEntry.Path, "Fonts", "legacy-appearance.bundle");
                bundle = AssetBundle.LoadFromFile(path);
                if (bundle == null) throw new InvalidOperationException("Cannot load legacy appearance bundle.");
                foreach (Sprite sprite in bundle.LoadAllAssets<Sprite>())
                {
                    if (!sprites.ContainsKey(sprite.name)) sprites.Add(sprite.name, sprite);
                }
                floorMaterial = bundle.LoadAsset<Material>("legacy-floor.mat");
                Shader floorShader = Shader.Find("ADOFAI/FloorSprite");
                if (floorMaterial != null && floorShader != null)
                {
                    // Its fragment math equals the old Floor shader with black CommentColor.a = Shadow.
                    floorMaterial.shader = floorShader; floorMaterial.EnableKeyword("PIXELSNAP_ON");
                    floorMaterial.SetColor(CommentColor,Color.clear);
                }
                if (floorMaterial == null || floorMaterial.shader == null || !floorMaterial.shader.isSupported)
                    throw new InvalidOperationException("Legacy floor shader is unavailable on this graphics API.");
                UnityEngine.Object.DontDestroyOnLoad(floorMaterial);
                if (Main.Logger != null) Main.Logger.Log("[Classic] Loaded classic tile sprites and floor material.");
                return true;
            }
            catch (Exception ex)
            {
                if (Main.Logger != null) Main.Logger.Error("[Classic] Legacy resources: " + ex.Message);
                // Keep native floor rendering when the shader is unavailable.
                floorMaterial = null;
                return bundle != null;
            }
        }
        private static Sprite Sprite(string name)
        {
            Sprite sprite;
            return Load() && sprites.TryGetValue(name, out sprite) ? sprite : null;
        }
        public static void Refresh(bool sweep)
        {
            bool active = Active;
            if (!active)
            {
                if (!applied) return;
                foreach (Action restore in undo.Values)
                    try { restore(); } catch (MissingReferenceException) { }
                undo.Clear();
                hitSizes.Clear();
                foreach (LegacyTile tile in tiles) tile.Restore();
                tiles.Clear();
                applied = false;
                return;
            }
            if (applied && !sweep) return;
            if (!Load()) return;
            applied = true;
            if (driver == null)
            {
                GameObject host = new GameObject("ADOFAI+ Classic Appearance");
                UnityEngine.Object.DontDestroyOnLoad(host);
                driver = host.AddComponent<LegacyAppearanceDriver>();
            }
            foreach (scrFloor floor in UnityEngine.Object.FindObjectsOfType<scrFloor>(true)) ApplyFloor(floor);
            foreach (scrHitTextMesh hit in UnityEngine.Object.FindObjectsOfType<scrHitTextMesh>(true)) StyleHit(hit);
        }
        public static void Tick()
        {
            Refresh(false);
            if (!Active) return;
            for (int i = tiles.Count - 1; i >= 0; i--)
            {
                if (!tiles[i].Valid) { tiles[i].Restore(); tiles.RemoveAt(i); }
                else tiles[i].UpdateVisual();
            }
        }
        public static void StyleHit(scrHitTextMesh hit)
        {
            if (!Active || hit == null || hit.text == null) return;
            TMP_Text text = hit.text;
            float spacing = text.characterSpacing; bool kerning = text.enableKerning;
            float size; int id=text.GetInstanceID();
            if(!hitSizes.TryGetValue(id,out size)) { size=text.fontSize; hitSizes[id]=size; }
            Save(text,"hitSpacing",delegate { if(text!=null){text.characterSpacing=spacing;text.enableKerning=kerning;text.fontSize=size;} });
            text.characterSpacing = 0f; text.enableKerning = true;
            text.fontSize=size*.82f;
            if (hit.xPerfectBorder != null)
            {
                TMP_Text border = hit.xPerfectBorder; float original = border.characterSpacing;
                float borderSize; int borderId=border.GetInstanceID();
                if(!hitSizes.TryGetValue(borderId,out borderSize)) {borderSize=border.fontSize;hitSizes[borderId]=borderSize;}
                Save(border,"hitSpacing",delegate {if(border!=null){border.characterSpacing=original;border.fontSize=borderSize;}});
                border.characterSpacing = 0f; border.fontSize=borderSize*.82f;
            }
        }
        private static bool IsPortalFloor(scrFloor floor)
        {
            if(floor==null)return false;
            if(floor.isportal || floor.levelnumber!=Portal.None || floor.checkIsPortal)return true;
            Sprite sprite=floor.floorRenderer!=null?floor.floorRenderer.sprite:null;
            return sprite!=null && sprite.name.IndexOf("portal",StringComparison.OrdinalIgnoreCase)>=0;
        }
        public static void ApplyFloor(scrFloor floor)
        {
            if (!Active || floor == null || floor.floorRenderer == null || floorMaterial == null || Patches.IsLevelEditor() || IsPortalFloor(floor)) return;
            LegacyTile tile = floor.GetComponent<LegacyTile>();
            if (tile == null) { tile = floor.gameObject.AddComponent<LegacyTile>(); tiles.Add(tile); }
            tile.Configure(floor);
        }
        public sealed class LegacyTile : MonoBehaviour
        {
            private scrFloor floor;
            private Renderer original;
            private Material originalMaterial, legacyMaterial;
            private int currentStyle = -1;
            private Sprite originalSprite;
            private readonly MaterialPropertyBlock originalProperties = new MaterialPropertyBlock();
            private readonly MaterialPropertyBlock hiddenProperties = new MaterialPropertyBlock();
            private bool bodyHidden;
            private SpriteRenderer overlay;
            private Sprite replacement;
            private double entry = double.NaN, exit = double.NaN;
            private int style = -1;
            public bool Valid { get { return floor != null && original != null; } }
            public void Configure(scrFloor value)
            {
                if (floor == null)
                {
                    floor = value; original = value.floorRenderer.renderer;
                    if (original == null) return;
                    originalMaterial = original.sharedMaterial; original.GetPropertyBlock(originalProperties);
                    SpriteRenderer source = original as SpriteRenderer;
                    if (source != null) originalSprite = source.sprite;
                }
                if (currentStyle < 0) currentStyle = (int)value.initialTrackStyle;
                UpdateVisual();
            }
            public void SetStyle(TrackStyle value) { currentStyle = (int)value; UpdateVisual(); }
            public void UpdateVisual()
            {
                if (!Valid || !Active || !gameObject.activeInHierarchy) return;
                SpriteRenderer source = original as SpriteRenderer;
                if(IsPortalFloor(floor))
                {
                    if(bodyHidden){original.SetPropertyBlock(originalProperties);bodyHidden=false;}
                    if(overlay!=null)overlay.enabled=false;
                    if(source!=null && legacyMaterial!=null && floor.floorRenderer.material==legacyMaterial)
                    {
                        if(source.sprite==replacement)source.sprite=originalSprite;
                        floor.floorRenderer.SetMaterial(originalMaterial);
                    }
                    replacement=null;entry=exit=double.NaN;style=-1;
                    return;
                }
                if (source != null)
                {
                    Sprite native = source.sprite;
                    if (native == replacement) return;
                    Sprite old = native != null ? Sprite(native.name) : null;
                    if (old != null)
                    {
                        if (replacement != native) originalSprite = native;
                        replacement = old; source.sprite = old;
                        if (legacyMaterial == null) legacyMaterial = new Material(floorMaterial);
                        if (floor.floorRenderer.material != legacyMaterial) floor.floorRenderer.SetMaterial(legacyMaterial);
                    }
                    return;
                }
                // Preserve custom images, nonstandard geometry, holds and newer styles.
                bool supported = floor.customTexture == null && !floor.freeroamGenerated && floor.tapsNeeded <= 1 && floor.holdLength == 0 &&
                    currentStyle >= 0 && currentStyle <= 3;
                if (supported && (entry != floor.entryangle || exit != floor.exitangle || style != currentStyle))
                {
                    entry = floor.entryangle; exit = floor.exitangle; style = currentStyle;
                    int angle = Mathf.RoundToInt((float)scrMisc.getAcuteAngle(entry,exit)*Mathf.Rad2Deg);
                    string group = floor.midSpin && angle == 0 ? "arrMidspin" : angle == 90 ? "arr90" : angle == 129 ? "arr128" : "arr"+angle;
                    replacement = bundle.LoadAsset<Sprite>("tiles/"+group+"/"+style+".sprite");
                    if (replacement != null && overlay == null)
                    {
                        GameObject go = new GameObject("Classic2019Tile"); go.transform.SetParent(original.transform,false);
                        overlay = go.AddComponent<SpriteRenderer>(); overlay.sharedMaterial = floorMaterial;
                    }
                    if (replacement != null)
                    {
                        float turn = (float)scrMisc.mod(exit-entry,Math.PI*2);
                        float rotation = 90f + (float)(turn > Math.PI ? exit : entry)*Mathf.Rad2Deg;
                        overlay.transform.rotation = floor.transform.rotation * Quaternion.Euler(0f,0f,-rotation);
                        overlay.sprite = replacement;
                    }
                }
                Material current = floor.floorRenderer.material;
                bool nativeActive = current == null || !current.HasProperty(ActiveProperty) || current.GetInt(ActiveProperty) != 0;
                bool show = supported && replacement != null && overlay != null && nativeActive;
                if (show)
                {
                    // _Active suppresses only the mesh body/shadow. Native icons and visibility callbacks remain live.
                    original.GetPropertyBlock(hiddenProperties); hiddenProperties.SetFloat(ActiveProperty,0f);
                    original.SetPropertyBlock(hiddenProperties); bodyHidden=true;
                }
                else if(bodyHidden) { original.SetPropertyBlock(originalProperties); bodyHidden=false; }
                if (overlay == null) return;
                overlay.enabled = show && original.enabled && !original.forceRenderingOff;
                if (!show) return;
                overlay.sortingLayerID = original.sortingLayerID; overlay.sortingOrder = original.sortingOrder - 1;
                overlay.color = floor.floorRenderer.color;
                tileProperties.Clear();
                tileProperties.SetFloat(Flash,current!=null&&current.HasProperty(Flash)?current.GetFloat(Flash):0f);
                float shadow=current!=null&&current.HasProperty(Shadow)?current.GetFloat(Shadow):0f;
                tileProperties.SetColor(CommentColor,new Color(0f,0f,0f,shadow));
                tileProperties.SetFloat(Alpha,current!=null&&current.HasProperty(Alpha)?current.GetFloat(Alpha):1f);
                overlay.SetPropertyBlock(tileProperties);
            }
            public void Restore()
            {
                if (original != null)
                {
                    if(bodyHidden) original.SetPropertyBlock(originalProperties);
                    SpriteRenderer source = original as SpriteRenderer;
                    if (source != null)
                    {
                        if(replacement!=null && source.sprite==replacement)source.sprite=originalSprite;
                        if(legacyMaterial!=null && floor!=null && floor.floorRenderer!=null && floor.floorRenderer.material==legacyMaterial)
                            floor.floorRenderer.SetMaterial(originalMaterial);
                    }
                }
                if (legacyMaterial != null) UnityEngine.Object.Destroy(legacyMaterial);
                if (overlay != null) UnityEngine.Object.Destroy(overlay.gameObject);
                UnityEngine.Object.Destroy(this);
            }
        }
        public sealed class LegacyAppearanceDriver : MonoBehaviour { private void LateUpdate() { Tick(); } }
        [HarmonyPatch(typeof(scrFloor),"Start")]
        private static class FloorStyle { private static void Postfix(scrFloor __instance) { if(Active&&Load()) ApplyFloor(__instance); } }
        [HarmonyPatch(typeof(scrFloor),"SetTrackStyle")]
        private static class FloorTrackStyle { private static void Postfix(scrFloor __instance, TrackStyle __0) { if(!Active)return; ApplyFloor(__instance); LegacyTile tile=__instance.GetComponent<LegacyTile>(); if(tile!=null)tile.SetStyle(__0); } }
        [HarmonyPatch(typeof(scrHitTextMesh),"Show")]
        private static class HitStyle { [HarmonyPriority(Priority.Last)] private static void Postfix(scrHitTextMesh __instance) { StyleHit(__instance); } }
    }
}
