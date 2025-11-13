// GBZLLEMods.cs  (net472 / C# 7.3 / BepInEx IL2CPP)
// Keys: P=Place mode, Q/E=Rotate, LMB=Place once, L=Scene guard toggle,
//       T=Trigger toggle, Y=Static toggle, F7=Reset all, H=HUD toggle,
//       I=Dump debug, J=Force next layer (test)

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Collections;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.UI;
using UnityEngine.Events;
using UnityEngine.TextCore; // สำหรับ FaceInfo ฯลฯ
using TMPro;
using static GBZLLEMods.Plugin;



namespace GBZLLEMods
{
    [BepInPlugin("tk.GBZLLEMods", "Living Life Extended Mods", "0.1.0")]
    public class Plugin : BasePlugin
    {
        internal static ManualLogSource L;
        internal static string SavePath;
        private Harmony _harmony;

        internal static new void Log(string msg)
        {
            L?.LogInfo(msg);
        }
        public override void Load()
        {
            L = base.Log;
            FontBundle.Init(L);

            FontBundle.Debug_SpawnProofLabel();
            FontBundle.DumpDiagnostics();
            FontBundle.ForceSwapAll();

            _harmony = new Harmony("tk.GBZLLEMods");
            try { _harmony.PatchAll(); }  // หรือจะระบุแอสเซมบลีย์ให้ชัดก็ได้: _harmony.PatchAll(typeof(Plugin).Assembly);
            catch (System.Exception ex) { L.LogError("Harmony.PatchAll failed: " + ex); }

            // ensure localized TMP hooks are applied once fonts are ready
            try { LatePatches.TryPatchLocalizedTMP(_harmony); }
            catch (System.Exception ex) { L.LogError("[LLE] TryPatchLocalizedTMP failed: " + ex); }


            SavePath = Path.Combine(Paths.ConfigPath, "GBZLLEMods_Placed.json");

            // ลงทะเบียน MonoBehaviour ฝั่ง IL2CPP (ต้องมีทั้ง ctor IntPtr และ default ctor)
            try { ClassInjector.RegisterTypeInIl2Cpp<Tk_Placer>(); } catch { }

            var host = new GameObject("Tk_ModHost");
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.hideFlags = HideFlags.HideAndDontSave;
            host.AddComponent<Tk_Placer>();

            // ข้อความนี้ใช้ ASCII ล้วน ๆ กันอักขระพิเศษทำ parser เพี้ยน
            L.LogInfo("GBZLLEMods v0.4.9 loaded. P=Place, Q/E=Rotate, Z/C=UpDown, LMB=Place(once&exit), T=Trigger, Y=Static, F7=Reset, L=Guard, H=HUD, I=Dump, J=NextLayer");
            L?.LogInfo($"[Env] unity={Application.unityVersion} platform={Application.platform}");

            FontBundle.Init(L);

            // LLE: register and start debug driver (font probe)
            try
            {
                ClassInjector.RegisterTypeInIl2Cpp<LLE_DebugDriver>();
            }
            catch {} // เผื่อถูก register ไปแล้วจากรอบก่อน

            var _lleDebugObj = new GameObject("LLE_DebugDriver");
            GameObject.DontDestroyOnLoad(_lleDebugObj);
            _lleDebugObj.hideFlags = HideFlags.DontSave;
            _lleDebugObj.AddComponent<LLE_DebugDriver>();
            new GameObject("GBZ_FontProbe").AddComponent<GBZ_FontProbe>();
        

        }
    }

    internal static class GBZ_FindFontFromGameBundles
    {
        internal const string FontAssetName = "Sarabun-Medium SDF";          // TMP_FontAsset (MonoBehaviour)
        internal const string MatAssetName  = "Sarabun-Medium SDF Material";  // Material
        internal const string AtlasName     = "Sarabun-Medium SDF Atlas";     // Texture2D

        internal static TMP_FontAsset Font;
        internal static Material Mat;
        internal static Texture2D Atlas;

        internal static bool TryResolveFromLoadedBundles()
        {
            Font = null; Mat = null; Atlas = null;

            var list = new List<AssetBundle>();
            var ie = AssetBundle.GetAllLoadedAssetBundles();
            if (ie != null)
            {
                var nongeneric = (System.Collections.IEnumerable)ie;
                var it = nongeneric.GetEnumerator();
                while (it.MoveNext())
                {
                    var abx = it.Current as AssetBundle;
                    if (abx != null) list.Add(abx);
                }
            }
            var bundlesArr = list.ToArray();


            int scanned = 0, hits = 0;
            for (int i = 0; i < bundlesArr.Length; i++)
            {
                var ab = bundlesArr[i];

                scanned++;
                if (ab == null) continue;

                // ลองดึงโดยใช้ชื่อ m_Name ที่เราตั้งใน UABE
                if (Font == null)
                {
                    try { Font = ab.LoadAsset<TMP_FontAsset>(FontAssetName); } catch { }
                }
                if (Mat == null)
                {
                    try { Mat = ab.LoadAsset<Material>(MatAssetName); } catch { }
                }
                if (Atlas == null)
                {
                    try { Atlas = ab.LoadAsset<Texture2D>(AtlasName); } catch { }
                }

                if (Font != null || Mat != null || Atlas != null) hits++;
                if (Font != null && Mat != null && Atlas != null) break;
            }


            Plugin.Log($"[GBZFont] scannedBundles={scanned} foundBundles={hits} Font:{(Font ? Font.name : "null")} Mat:{(Mat ? Mat.name : "null")} Atlas:{(Atlas ? Atlas.name : "null")}");

            if (Font == null || Mat == null || Atlas == null) return false;

            // ผูก texture กลับให้แน่ใจ (กันเคส reference หลุดตอนยัดผ่าน UABE)
            if (Mat.HasProperty("_FaceTex")) Mat.SetTexture("_FaceTex", Atlas);
            if (Mat.HasProperty("_MainTex")) Mat.SetTexture("_MainTex", Atlas);
            Font.material = Mat;

            // ตั้งเป็นดีฟอลต์ให้ TMP ถ้าระบบมี TMP_Settings
            if (TMP_Settings.instance != null)
            {
                // ส่วนใหญ่จะใช้ได้แบบนี้
                TMP_Settings.defaultFontAsset = Font;
            }

            // รายงานสถานะเชิงลึก (เช็ค linkage)
            var hasFace = Mat.HasProperty("_FaceTex") && (Mat.GetTexture("_FaceTex") == Atlas);
            var hasMain = Mat.HasProperty("_MainTex") && (Mat.GetTexture("_MainTex") == Atlas);
            Plugin.Log($"[GBZFont] link Mat->_FaceTex:{hasFace} Mat->_MainTex:{hasMain} TMP.default={(TMP_Settings.defaultFontAsset ? TMP_Settings.defaultFontAsset.name : "null")}");

            return true;
        }

        internal static int ForceApplyToAllTMP()
        {
            var arr = Resources.FindObjectsOfTypeAll<TMP_Text>() ?? new TMP_Text[0];
            foreach (var t in arr)
            {
                if (t == null) continue;
                t.font = Font;
                var r = t.GetComponent<Renderer>();
                if (r != null && Mat != null) r.sharedMaterial = Mat;
                //t.UpdateFontAsset();
                t.ForceMeshUpdate();
            }
            return arr.Length;
        }
    }

    // ตัวบูตให้รันหลังซีนเปิด เพื่อให้แน่ใจว่าบันเดิลเกมถูกโหลดแล้ว
    internal class GBZ_FontProbe : MonoBehaviour
    {
        private void Awake() { DontDestroyOnLoad(gameObject); StartCoroutine("Run"); }

        private IEnumerator Run()
        {
            // หน่วงเล็กน้อยให้เกมโหลด addressables/bundles เสร็จ
            yield return null; yield return null; yield return new WaitForSeconds(0.3f);

            // สแกนหาในบันเดิลที่ "เกม" โหลดมาแล้ว
            var ok = GBZ_FindFontFromGameBundles.TryResolveFromLoadedBundles();
            Plugin.Log($"[GBZFont] resolve-from-game-bundles: {ok}");

            if (ok)
            {
                // ออปชัน: บังคับใส่ให้ทุก TMP_Text ที่มีตอนนี้ เพื่อเช็คผลแบบเห็นชัดทันที
                var n = GBZ_FindFontFromGameBundles.ForceApplyToAllTMP();
                Plugin.Log($"[GBZFont] force-applied to {n} TMP_Text objects");
            }
        }
    }


    // ===== FontBundle: โหลดฟอนต์จาก AssetBundle ชื่อ GBZLLE_1.bundle =====
    internal static class FontBundle
    {
        internal static bool IsReadyText  { get; private set; }
        internal static bool IsReadyTMP   { get; private set; }
        internal static Font Legacy       { get; private set; }
        internal static TMPro.TMP_FontAsset TMP { get; private set; }
        public static Material TMPMat { get; internal set; }

        internal static void SetTMPMatIfNull(Material m)
        {
            if (m == null) return;
            if (TMPMat == null) TMPMat = m;
        }
        static AssetBundle _ab;
        static bool _inited;
        static ManualLogSource _log;

        public static void Init(ManualLogSource log)
        {
            try
            {
                Legacy = null; TMP = null; TMPMat = null;
                IsReadyText = false; IsReadyTMP = false;

                string root = BepInEx.Paths.PluginPath;
                string[] bundleNames = { "lle_fonts.bundle", "lle_fonts", "fonts_lle.bundle", "fonts_lle", "GBZLLE_1.bundle" };

                // เพิ่มเส้นทางที่อิงจากตำแหน่ง DLL จริงของปลั๊กอิน (กันกรณีวางไว้ในโฟลเดอร์แยก)
                string asmDir   = System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                string asmFonts = System.IO.Path.Combine(asmDir ?? root, "Fonts");
                string plugDirName = new System.IO.DirectoryInfo(asmDir ?? root).Name;

                string[] dirs  = {
                    System.IO.Path.Combine(root, "GBZ.LLE", "Fonts"),
                    System.IO.Path.Combine(root, "GBZLLE",   "Fonts"),
                    System.IO.Path.Combine(root, "Fonts"),
                    root,
                    asmDir,
                    asmFonts
                };

                string bundlePath = null;
                foreach (var d in dirs)
                foreach (var n in bundleNames)
                {

                    var p = System.IO.Path.Combine(d, n);
                    if (System.IO.File.Exists(p)) { bundlePath = p; break; }
                }

                if (string.IsNullOrEmpty(bundlePath))
                {
                    log?.LogError("[FontBundle] Not found: lle_fonts bundle");
                    return;
                }

                Debug_ProbeBundleHeader(bundlePath); // <== ใหม่: โชว์ hint เวอร์ชัน Unity ของไฟล์

                var fi = new System.IO.FileInfo(bundlePath);
                log?.LogInfo($"[FontBundle] Using bundle: {bundlePath} size={fi.Length}");

                // 🔻 แทนบรรทัดเดิม `_ab = AssetBundle.LoadFromFile(bundlePath);` ด้วย block นี้ 🔻
                try
                {
                    _ab = AssetBundle.LoadFromFile(bundlePath);
                    log?.LogInfo($"[FontBundle] LoadFromFile result: {(_ab != null ? "OK" : "NULL")}");
                }
                catch (Exception e)
                {
                    log?.LogError($"[FontBundle] LoadFromFile EX: {e.GetType().Name}: {e.Message}");
                }
                // 🔺 จบส่วนที่เพิ่ม 🔺

                // *** จากตรงนี้ปล่อยโค้ดเดิมต่อได้เลย ***
                if (_ab == null)
                {
                    // ลองโหลดด้วยหน่วยความจำต่อ (กันเคส BuildTarget/flag บางแบบ)
                    try
                    {
                        var bytes = System.IO.File.ReadAllBytes(bundlePath);
                        log?.LogInfo($"[FontBundle] Read bytes len={(bytes?.Length ?? 0)}");
                        if (bytes != null && bytes.Length > 0)
                        {
                            _ab = AssetBundle.LoadFromMemory(bytes);
                            log?.LogInfo($"[FontBundle] LoadFromMemory -> {(_ab != null ? "OK" : "NULL")}");
                        }
                    }
                    catch (Exception e)
                    {
                        log?.LogError($"[BundleCheck] ReadBytes failed: {e.Message}");
                    }

                    if (_ab == null)
                    {
                        log?.LogError("[BundleCheck] FAIL: _ab=null (LoadFromFile & LoadFromMemory failed)");
                        return; // เคารพกติกา "font bundle only" – ถ้าโหลดไม่ได้ ให้จบที่นี่
                    }
                }



                // มาถึงตรงนี้คือโหลดได้แล้ว: รายงาน "Loaded" + ลิสต์ asset + สแกน TMP
                log?.LogInfo("[FontBundle] Loaded: " + bundlePath);
                Debug_ListAllAssetsInBundle();

                // ==== NEW: ใช้โหลดแบบเจาะชนิด (IL2CPP-friendly) ====
                // ==== Non-Generic load (IL2CPP friendly): ใช้ Il2CppType.Of(...) + overload ที่รับ Type ====
                try
                {
                    var tTMP  = Il2CppInterop.Runtime.Il2CppType.Of<TMPro.TMP_FontAsset>();
                    var tMat  = Il2CppInterop.Runtime.Il2CppType.Of<UnityEngine.Material>();
                    var tFont = Il2CppInterop.Runtime.Il2CppType.Of<UnityEngine.Font>();

                    var names = _ab.GetAllAssetNames();
                    for (int i = 0; i < names.Length && (TMP == null || TMPMat == null || Legacy == null); i++)
                    {
                        var n = names[i];

                        // TMP_FontAsset
                        if (TMP == null)
                        {
                            try {
                                var o = _ab.LoadAsset(n, tTMP);
                                if (o) TMP = o.TryCast<TMPro.TMP_FontAsset>();
                            } catch {}
                        }

                        // Material (shader มีคำว่า TextMeshPro)
                        if (TMPMat == null)
                        {
                            try {
                                var o = _ab.LoadAsset(n, tMat);
                                var m = o.TryCast<Material>();
                                if (m && m.shader && m.shader.name != null &&
                                    m.shader.name.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0)
                                    TMPMat = m;
                            } catch {}
                        }

                        // Legacy Font (ถ้ามี)
                        if (Legacy == null)
                        {
                            try {
                                var o = _ab.LoadAsset(n, tFont);
                                var f = o.TryCast<Font>();
                                if (f) Legacy = f;
                            } catch {}
                        }
                    }

                    // ถ้ายังไม่มี Mat ให้ยืมจาก TMP
                    if (TMP != null && TMPMat == null) { try { TMPMat = TMP.material; } catch {} }

                    log?.LogInfo("[FontBundle/NonGeneric] TMP=" + (TMP ? TMP.name : "<null>")
                            + " Mat=" + (TMPMat ? TMPMat.name : "<null>")
                            + " Legacy=" + (Legacy ? Legacy.name : "<null>"));
                }
                catch (Exception ex)
                {
                    log?.LogWarning("[FontBundle/NonGeneric] EX: " + ex.Message);
                }

                // พร้อมใช้งานเมื่อมี TMP และ Mat
                IsReadyTMP = (TMP != null && TMPMat != null);
                if (IsReadyTMP) log?.LogInfo($"[FontBundle] Ready TMP={TMP.name} Mat={TMPMat.name}");

                // ถ้าได้ TMP แล้วแต่ยังไม่มี Mat → ดึงจาก TMP.material
                if (TMP != null && TMPMat == null)
                {
                    try { TMPMat = TMP.material; } catch {}
                }

                // พร้อมใช้งานเมื่อมี TMP และ Mat
                IsReadyTMP = (TMP != null && TMPMat != null);
                if (IsReadyTMP)
                {
                    log?.LogInfo($"[FontBundle] Ready TMP={TMP.name} Mat={TMPMat.name}");
                }


                try
                {
                    int tmp = 0, matTmp = 0, legacy = 0;
                    var all = _ab.LoadAllAssets();
                    for (int i = 0; i < all.Length; i++)
                    {
                        var o = all[i]; if (!o) continue;

                        if (o is TMPro.TMP_FontAsset) tmp++;
                        else if (o is Material m)
                        {
                            try
                            {
                                if (m && m.shader && m.shader.name != null &&
                                    m.shader.name.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    matTmp++;
                                }
                            }
                            catch {}
                        }
                        else if (o is Font) legacy++;
                    }
                    log?.LogInfo($"[FontBundle] ScanTMP: tmp={tmp} matTMP={matTmp} legacyFonts={legacy}");
                }
                catch {}

                if (_ab != null)
                {
                    // quick bundle scan → confirm TMP presence + pick first if not yet set
                    int __cntTMP = 0, __cntMat = 0, __cntMatTMP = 0, __cntFont = 0;
                    TMPro.TMP_FontAsset __firstTMP = null;
                    Material __firstTMPMat = null;

                    try
                    {
                        var __names = _ab.GetAllAssetNames();
                        for (int __i = 0; __i < __names.Length; __i++)
                        {
                            var __n = __names[__i];
                            UnityEngine.Object __o = null;
                            try { __o = _ab.LoadAsset(__n); } catch {}

                            if (__o is TMPro.TMP_FontAsset __t)
                            {
                                __cntTMP++;
                                if (__firstTMP == null) __firstTMP = __t;
                            }
                            else if (__o is Material __m)
                            {
                                __cntMat++;
                                var __sh = (__m && __m.shader) ? __m.shader.name : null;
                                if (!string.IsNullOrEmpty(__sh) && __sh.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    __cntMatTMP++;
                                    if (__firstTMPMat == null) __firstTMPMat = __m;
                                }
                            }
                            else if (__o is Font)
                            {
                                __cntFont++;
                            }
                        }
                    }
                    catch {}

                    log?.LogInfo($"[FontBundle] ScanTMP: tmp={__cntTMP} matTMP={__cntMatTMP} mat={__cntMat} legacy={__cntFont}");

                    if (TMP == null && __firstTMP != null) TMP = __firstTMP;
                    if (TMPMat == null && __firstTMPMat != null) TMPMat = __firstTMPMat;
                }


                if (_ab == null)
                {
                    // Fallback: ลองโหลดจาก memory เพื่อแยกปัญหา path / permission
                    try
                    {
                        var bytes = File.ReadAllBytes(bundlePath);
                        if (bytes != null && bytes.Length > 0)
                            _ab = AssetBundle.LoadFromMemory(bytes);
                    }
                    catch (Exception e)
                    {
                        log?.LogError($"[BundleCheck] Read bytes failed: {e.Message}");
                    }

                    if (_ab == null)
                    {
                        log?.LogError("[BundleCheck] FAIL: _ab=null (LoadFromFile & LoadFromMemory failed)");
                        return; // เคารพกฎ “ใช้เฉพาะฟอนต์จากบันเดิล” จบการ init ที่นี่
                    }
                }


                log?.LogInfo("[FontBundle] Loaded: " + bundlePath);
                Debug_ListAllAssetsInBundle();
                try
                {
                    int __tmp = 0, __matTmp = 0, __font = 0;
                    var __all = _ab.LoadAllAssets();
                    for (int __i = 0; __i < __all.Length; __i++)
                    {
                        var o = __all[__i];
                        if (!o) continue;

                        if (o is TMPro.TMP_FontAsset)
                        {
                            __tmp++;
                        }
                        else if (o is Material m)
                        {
                            try
                            {
                                if (m && m.shader && m.shader.name != null &&
                                    m.shader.name.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    __matTmp++;
                                }
                            }
                            catch {}
                        }

                        else if (o is Font)
                        {
                            __font++;
                        }
                    }
                    log?.LogInfo($"[FontBundle] ScanTMP: tmp={__tmp} matTMP={__matTmp} legacyFonts={__font}");
                }
                catch {}


                // ไล่ชื่อ asset แล้วโหลดเฉพาะชนิดที่ต้องการ (IL2CPP-friendly)
                var assetNames = _ab.GetAllAssetNames();
                for (int i = 0; i < assetNames.Length && (TMP == null || TMPMat == null || Legacy == null); i++)
                {
                    var n = assetNames[i];
                    if (TMP == null)    { try { TMP    = _ab.LoadAsset<TMPro.TMP_FontAsset>(n); } catch {} }
                    if (TMPMat == null)
                    {
                        try {
                            var m = _ab.LoadAsset<Material>(n);
                            if (m && m.shader && m.shader.name.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0)
                                TMPMat = m;
                        } catch {}
                    }
                    if (Legacy == null) { try { Legacy = _ab.LoadAsset<Font>(n); } catch {} }
                }

                // ----- เพิ่มเติม: brute-force + สรุปผล (deduped) -----
                int __cntTMP_A = 0, __cntMat_A = 0, __cntMatTMP_A = 0;
                if (TMP == null || TMPMat == null)
                {
                    try
                    {
                        var __all = _ab.LoadAllAssets();
                        for (int i = 0; i < __all.Length && (TMP == null || TMPMat == null); i++)
                        {
                            var o = __all[i]; if (!o) continue;

                            // TMP_FontAsset
                            if (TMP == null)
                            {
                                try { var t = o as TMPro.TMP_FontAsset; if (t) { TMP = t; __cntTMP_A++; } } catch {}
                            }

                            // Material (shader มีคำว่า TextMeshPro)
                            try
                            {
                                var mm = o as Material;
                                if (mm && mm.shader && mm.shader.name != null &&
                                    mm.shader.name.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    __cntMatTMP_A++;
                                    if (TMPMat == null) TMPMat = mm;
                                }
                            }
                            catch {}
                        }
                    }
                    catch {}
                }

                Plugin.L?.LogInfo($"[FontBundle] ScanTMP(A): tmp={(TMP?1:0)} matTMP={(__cntMatTMP_A>0?__cntMatTMP_A: (TMPMat?1:0))}");

                // พร้อมใช้งานเมื่อมี TMP และ Mat
                if (TMP && TMPMat) { IsReadyTMP = true; Plugin.L?.LogInfo($"[FontBundle] Ready TMP={TMP.name} Mat={TMPMat.name}"); }




                // ===== Fallback: สแกนทั้งบันเดิลแบบ brute-force =====
                if (TMP == null || TMPMat == null)
                {
                    try
                    {
                        var all = _ab.LoadAllAssets();
                        for (int i = 0; i < all.Length && (TMP == null || TMPMat == null); i++)
                        {
                            var o = all[i]; if (!o) continue;

                            // TMP_FontAsset
                            if (TMP == null)
                            {
                                try { var t = o.TryCast<TMPro.TMP_FontAsset>(); if (t) TMP = t; } catch {}
                            }

                            // Material ที่ shader มีคำว่า "TextMeshPro"
                            if (TMPMat == null)
                            {
                                try
                                {
                                    var m = o.TryCast<Material>();
                                    if (m && m.shader && m.shader.name != null &&
                                        m.shader.name.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0)
                                        TMPMat = m;

                                } catch {}
                            }
                        }
                    }
                    catch { /* ignore */ }
                }

                // ถ้า TMP มาแล้วแต่ไม่มี Mat → ดึงจาก font
                if (TMPMat == null && TMP != null)
                {
                    try { TMPMat = TMP.material; } catch {}
                }

                // สถานะพร้อมใช้งาน
                IsReadyText = (Legacy != null);
                IsReadyTMP  = (TMP != null);

                // log ให้เห็นผลลัพธ์
                try
                {
                    // ถ้ายังไม่เจอ ให้จับคู่ชื่อที่เราคอนเฟิร์ม (case-insensitive)
                    if (_ab != null)
                    {
                        if (TMP == null)
                        {
                            foreach (var n in _ab.GetAllAssetNames())
                            {
                                var low = n.ToLowerInvariant();
                                if (low.EndsWith("assets/fonts/sarabun-medium sdf.asset") || (low.EndsWith(".asset") && low.Contains("sdf")))
                                {
                                    try { TMP = _ab.LoadAsset<TMPro.TMP_FontAsset>(n); if (TMP != null) break; } catch {}
                                }
                            }
                        }
                        if (TMPMat == null)
                        {
                            foreach (var n in _ab.GetAllAssetNames())
                            {
                                var low = n.ToLowerInvariant();
                                if (low.EndsWith("assets/fonts/sarabun-medium sdf.mat") || (low.EndsWith(".mat") && low.Contains("sdf")))
                                {
                                    try
                                    {
                                        var m = _ab.LoadAsset<Material>(n);
                                        if (m != null && m.shader != null && m.shader.name.ToLowerInvariant().Contains("textmeshpro"))
                                        { TMPMat = m; break; }
                                    } catch {}
                                }
                            }
                        }
                    }

                    log?.LogInfo($"[FontBundle] Ready  Text={Legacy?.name ?? "-"}  TMP={TMP?.name ?? "-"}  Mat={TMPMat?.name ?? "-"}");

                }
                catch {}


                IsReadyTMP  = (TMP != null && TMPMat != null);
                IsReadyText = (Legacy != null);
                if (IsReadyTMP)  log?.LogInfo($"[FontBundle] TMP={TMP.name} MAT={TMPMat?.name}");
                if (IsReadyText) log?.LogInfo($"[FontBundle] Legacy={Legacy.name}");
            }
            catch { }
        }





        // ===== Helper: Create TMP_FontAsset จาก UnityEngine.Font แบบ robust + log =====
        private static TMPro.TMP_FontAsset CreateTMPFromFontRobust(Font src, BepInEx.Logging.ManualLogSource log)
        {
            TMPro.TMP_FontAsset tmp = null;

            // 1) วิธีปกติ (ปลอดภัยสุดและพอสำหรับเกมนี้)
            try
            {
                tmp = TMPro.TMP_FontAsset.CreateFontAsset(src);
                if (tmp != null)
                {
                    // พยายามบังคับ Dynamic atlas แบบ runtime โดย "สะท้อน" property หากมี (ไม่ผูก enum compile-time)
                    try
                    {
                        var prop = typeof(TMPro.TMP_FontAsset).GetProperty("atlasPopulationMode");
                        if (prop != null && prop.CanWrite && tmp != null)
                        {
                            var enumType = prop.PropertyType; // มักจะเป็น UnityEngine.TextCore.Text.AtlasPopulationMode
                            // ใช้ชื่อ "Dynamic" แบบไม่ต้องอ้าง enum ตรง ๆ
                            var dynValue = System.Enum.Parse(enumType, "Dynamic", true);
                            prop.SetValue(tmp, dynValue, null);
                        }
                    }
                    catch { /* ignore */ }

                    return tmp;
                }
            }
            catch (System.Exception ex)
            {
                try { log?.LogWarning("[FontBundle/TMP] CreateFontAsset(Font) failed: " + ex.Message); } catch {}
            }

            // 2) ไม้ตาย: ใช้ Arial builtin ให้แน่ใจว่ามี TMP สร้างขึ้นมาได้แน่
            // [BundleOnly] ตัด fallback Arial ออก
            


            return null;
        }

        static string FindBundlePath()
        {
            var roots = new[]{
                Paths.PluginPath,                     // ...\BepInEx\plugins
                Path.Combine(Paths.PluginPath, "Fonts"),
                Paths.GameRootPath,                   // โคนเกม
            };
            var names = new[]{
                "GBZLLE_1.bundle","gbzlle_1.bundle","gbzlle_1","GBZLLE_1"
            };

            foreach (var r in roots)
                foreach (var n in names)
                {
                    var p = Path.Combine(r, n);
                    if (File.Exists(p)) return p;
                }
            // เผื่อโดนเติมนามสกุลเอง
            foreach (var r in roots)
            {
                var hit = Directory.EnumerateFiles(r, "gbzlle_1*",
                        SearchOption.AllDirectories).FirstOrDefault();
                if (hit != null) return hit;
            }
            return null;
        }

        static AssetBundle LoadBundle(string path)
        {
            if (string.IsNullOrEmpty(path)) { Log("bundle path not found"); return null; }

            Log($"[FontBundle] Try LoadFromFile: {path}");
            var ab = AssetBundle.LoadFromFile(path);
            if (ab == null)
            {
                // ลองทาง UnityWebRequest เพื่อ error ที่อ่านง่ายกว่า
                //var uri = new System.Uri(path);
                //using var req = UnityEngine.Networking.UnityWebRequestAssetBundle.GetAssetBundle(uri.AbsoluteUri);
                //var op = req.SendWebRequest();
                //while (!op.isDone) { } // ใน BepInEx IL2CPP จะใช้ coroutine ก็ได้
                //if (req.result == UnityEngine.Networking.UnityWebRequest.Result.Success)
                //    ab = UnityEngine.Networking.DownloadHandlerAssetBundle.GetContent(req);
                //else
                //    Log($"[FontBundle] UWR fail: {req.error}");
            }

            if (ab != null)
            {
                foreach (var n in ab.GetAllAssetNames())
                    Log($"[FontBundle] asset: {n}");
            }
            else Log("[FontBundle] ab == null");
            return ab;
        }


        // >>> ใส่เพิ่มในคลาส FontBundle
        internal static void TryGrabFontsFromGameHUD(BepInEx.Logging.ManualLogSource log)
        {
            try
            {
                // 1) พยายามดึงจาก TextMeshProUGUI ที่เกมโหลดอยู่แล้ว
                if (TMP == null || TMPMat == null)
                {
                    var tmps = Resources.FindObjectsOfTypeAll<TMPro.TextMeshProUGUI>();
                    for (int i = 0; i < tmps.Length; i++)
                    {
                        var t = tmps[i];
                        if (t == null) continue;
                        if (TMP == null && t.font != null) TMP = t.font;
                        if (TMPMat == null)
                        {
                            var m = t.fontSharedMaterial != null ? t.fontSharedMaterial : t.fontMaterial;
                            if (m != null) TMPMat = m;
                        }
                        if (TMP != null && TMPMat != null) break;
                    }
                }

                // 2) ถ้ายังไม่มี TMP font เลย ลองหยิบฟอนต์อะไรก็ได้ที่อยู่ในหน่วยความจำ
                if (TMP == null)
                {
                    var any = Resources.FindObjectsOfTypeAll<TMPro.TMP_FontAsset>();
                    if (any != null && any.Length > 0) TMP = any[0];
                }

                // 3) Legacy UI.Text — หยิบฟอนต์จาก UI.Text บน HUD
                if (Legacy == null)
                {
                    var texts = Resources.FindObjectsOfTypeAll<UnityEngine.UI.Text>();
                    for (int i = 0; i < texts.Length; i++)
                    {
                        var t = texts[i];
                        if (t != null && t.font != null) { Legacy = t.font; break; }
                    }
                }

                // 4) ถ้ายังไม่มีจริง ๆ เอาฟอนต์อะไรก็ได้ในหน่วยความจำ
                if (Legacy == null)
                {
                    var fonts = Resources.FindObjectsOfTypeAll<Font>();
                    if (fonts != null && fonts.Length > 0) Legacy = fonts[0];
                }

                // บันทึกสถานะไว้ใน Log เพื่อดีบัก
                // --- finalize readiness (bundle-only): force-create TMP from Legacy + set defaults ---
                if (TMP == null && Legacy != null)
                {
                    // 2.1) ลอง explicit overload (IL2CPP-friendly)
                    try
                    {
                        // ใช้ตัวช่วย robust แทนเพื่อหลีกเลี่ยงการพึ่ง enum/โมดูล TextCore ตอน compile
                        TMP = CreateTMPFromFontRobust(Legacy, log);
                        Plugin.L.LogInfo("[FontBundle/CreateTMP] robust helper applied");
                    } catch {}

                    // 2.2) ถ้าไม่ได้ ลอง simple overload
                    if (TMP == null)
                    {
                        try
                        {
                            TMP = TMPro.TMP_FontAsset.CreateFontAsset(Legacy);
                            Plugin.L.LogInfo("[FontBundle/CreateTMP] simple overload OK");
                        } catch {}
                    }

                    // 2.3) ดึง Material + เซ็ต Shader ให้ถูกต้อง
                    if (TMP != null)
                    {
                        try { if (TMPMat == null) TMPMat = TMP.material; } catch {}
                        try { // อย่าอ้าง fontSharedMaterial กับ TMP_FontAsset (ไม่มีพร็อพนี้)
                            // ใช้ material ของ TMP_FontAsset เท่านั้น
                            if (TMPMat == null) TMPMat = TMP.material; 
                            } catch {}
                        try
                        {
                            if (TMPMat != null && (TMPMat.shader == null || TMPMat.shader.name.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) < 0))
                            {
                                var sh = Shader.Find("TextMeshPro/Distance Field");
                                if (sh != null) TMPMat.shader = sh;
                            }
                        } catch {}

                        // 2.4) ตั้งเป็น default ของระบบ TMP ถ้ายังว่าง
                        try
                        {
                            if (TMPro.TMP_Settings.defaultFontAsset == null)
                                TMPro.TMP_Settings.defaultFontAsset = TMP;
                        } catch {}
                    }
                }

                // ถ้าแมทยังไม่มา แต่มี TMP แล้ว → รับจาก TMP
                if (TMPMat == null && TMP != null)
                {
                    try { TMPMat = TMP.material; } catch {}
                }


                // ประกาศสถานะให้ระบบรู้ว่าพร้อมใช้งานแล้ว
                IsReadyText = (Legacy != null);
                IsReadyTMP  = (TMP != null);

                try
                {
                    log?.LogInfo("[FontBundle/Apply] Text=" + (IsReadyText ? Legacy.name : "-")
                        + " TMP=" + (IsReadyTMP ? TMP.name : "-")
                        + " Mat=" + (TMPMat ? TMPMat.name : "-"));
                }
                catch {}

            }
            catch (Exception ex)
            {
                try { log?.LogWarning("[FontBundle/Fallback] failed: " + ex); } catch {}
            }
        }


                // === Apply helpers for UI.Text / TMP ===
        public static void ApplyTo(UnityEngine.UI.Text uiText)
        {
            if (uiText == null) return;
            try
            {
                if (IsReadyText && Legacy != null)
                {
                    if (uiText.font != Legacy)
                    {
                        uiText.font = Legacy;
                        try { uiText.material = Legacy.material; } catch { /* some UIs disallow set */ }
                    }
                }
                // else: let caller fallback (builtin/OS font) – no-op
            }
            catch { /* ignore */ }
        }

        public static void ApplyTo(TMPro.TMP_Text t)
        {
            if (!IsReadyTMP || t == null) return;
            t.font = TMP;
            if (TMPMat != null) t.fontSharedMaterial = TMPMat;

            // กันปัญหา shader จากบันเดิล
            var s = Shader.Find("TextMeshPro/Distance Field");
            if (s != null && t.fontMaterial != null) t.fontMaterial.shader = s;
        }

        internal static bool TryProvideByName(string name, out UnityEngine.Object obj)
        {
            obj = null;
            if (_ab == null || string.IsNullOrEmpty(name)) return false;

            try
            {
                var n = name.ToLowerInvariant();
                var names = _ab.GetAllAssetNames();
                for (int i = 0; i < names.Length; i++)
                {
                    var s = names[i];
                    if (s.EndsWith(name, System.StringComparison.OrdinalIgnoreCase)
                        || s.Contains(n))
                    {
                        // ลองโหลดแบบ typed ก่อน
                        var t = _ab.LoadAsset<TMPro.TMP_FontAsset>(s); if (t) { obj = t; return true; }
                        var m = _ab.LoadAsset<Material>(s);           if (m) { obj = m; return true; }
                        var f = _ab.LoadAsset<Font>(s);               if (f) { obj = f; return true; }

                        // สุดท้าย: แบบ untyped
                        var o = _ab.LoadAsset(s);                     if (o) { obj = o; return true; }
                    }
                }
            }
            catch { }
            return false;
        }

        internal static void DumpFontDiagnostics()
        {
            try
            {
                // 1) ค่า global/สรุป
                Plugin.L.LogInfo("[FontDiag] IsReadyText=" + IsReadyText + " IsReadyTMP=" + IsReadyTMP);
                try
                {
                    var def = TMPro.TMP_Settings.defaultFontAsset;
                    Plugin.L.LogInfo("[FontDiag] TMP_Settings.defaultFontAsset=" + (def ? def.name : "<null>"));
                } catch {}

                // 2) รายการ TMP_FontAsset ทั้งหมดในหน่วยความจำ
                try
                {
                    var tmps = Resources.FindObjectsOfTypeAll<TMPro.TMP_FontAsset>();
                    Plugin.L.LogInfo("[FontDiag] TMP_FontAsset count=" + (tmps != null ? tmps.Length : 0));
                    if (tmps != null)
                    {
                        for (int i = 0; i < tmps.Length; i++)
                        {
                            var t = tmps[i];
                            if (t == null) continue;
                            string matName = (t.material != null) ? t.material.name : "<null>";
                            Plugin.L.LogInfo($"[FontDiag]   TMP[{i}] name={t.name} mat={matName}");
                        }
                    }
                } catch {}

                // 3) รายการ TextMeshProUGUI ทั้งหมด + ฟ้อนต์/แมทที่ใช้อยู่
                try
                {
                    var labels = Resources.FindObjectsOfTypeAll<TMPro.TextMeshProUGUI>();
                    Plugin.L.LogInfo("[FontDiag] TextMeshProUGUI count=" + (labels != null ? labels.Length : 0));
                    if (labels != null)
                    {
                        for (int i = 0; i < labels.Length && i < 30; i++)
                        {
                            var t = labels[i];
                            if (t == null) continue;
                            string f = t.font ? t.font.name : "<null>";
                            string m = (t.fontSharedMaterial != null) ? t.fontSharedMaterial.name
                                    : (t.fontMaterial != null) ? t.fontMaterial.name : "<null>";
                            Plugin.L.LogInfo($"[FontDiag]   UGUI[{i}] go={t.gameObject.name} font={f} mat={m}");
                        }
                    }
                } catch {}

                // 4) สิ่งที่เราโหลดจาก bundle ตอนนี้
                try
                {
                    Plugin.L.LogInfo("[FontDiag] Bundle.Legacy=" + (Legacy ? Legacy.name : "<null>")
                        + " TMP=" + (TMP ? TMP.name : "<null>")
                        + " TMPMat=" + ((TMPMat != null) ? TMPMat.name : "<null>"));
                } catch {}
            }
            catch {}
        }



        // ====== FONT DEBUGGERS (Bundle-only) ======
        internal static void Debug_LogBundleBasics()
        {
            try {
                var root = BepInEx.Paths.PluginPath;
                var path = System.IO.Path.Combine(root, "GBZLLE_1.bundle");
                bool exists = System.IO.File.Exists(path);
                Plugin.L.LogInfo($"[FontDebug] Path={path} Exists={exists}");

                if (!exists) return;

                var fi = new System.IO.FileInfo(path);
                Plugin.L.LogInfo($"[FontDebug] Size={fi.Length} bytes  Modified={fi.LastWriteTimeUtc:O}");

                // SHA1
                using (var fs = fi.OpenRead())
                using (var sha = System.Security.Cryptography.SHA1.Create()) {
                    var hash = sha.ComputeHash(fs);
                    var hex = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                    Plugin.L.LogInfo($"[FontDebug] SHA1={hex}");
                }
            } catch (Exception ex) { Plugin.L.LogError("[FontDebug] Basics EX: " + ex.Message); }
        }

        internal static void Debug_ListAllAssetsInBundle()
        {
            if (_ab == null) { Plugin.L?.LogInfo("[FontBundle] asset: <none> (bundle not loaded)"); return; }
            var names = _ab.GetAllAssetNames();
            if (names == null || names.Length == 0)
            {
                Plugin.L?.LogInfo("[FontBundle] asset: <empty>");
                return;
            }
            foreach (var n in names)
                Plugin.L?.LogInfo($"[FontBundle] asset: {n}");
        }


        // === ADD BELOW: probe header (build Unity version) ===
        private static void Debug_ProbeBundleHeader(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                // อ่านแค่ 512 ไบต์แรกพอสำหรับข้อมูล header / engine string
                var head = File.ReadAllBytes(path);
                if (head == null || head.Length < 24) return;

                // หา “Unity” ในส่วนต้นไฟล์ เพื่อเดาเวอร์ชันที่ bundle ถูก build มา
                var txt = System.Text.Encoding.ASCII.GetString(head, 0, Math.Min(head.Length, 512));
                // เอาเฉพาะช่วงที่มีคำว่า Unity… ออกมา log ให้ตรวจเทียบ
                var idx = txt.IndexOf("Unity", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    var take = Math.Min(txt.Length - idx, 40);
                    var slice = txt.Substring(idx, take).Replace('\0', ' ');
                    Plugin.L.LogInfo($"[FontBundle/Header] hint=\"{slice}\"");
                }
            }
            catch (Exception e)
            {
                Plugin.L.LogWarning($"[FontBundle/Header] read failed: {e.Message}");
            }
        }


        internal static void ForceSwapAll()
        {
            if (!FontBundle.IsReadyTMP) return;

            TMP_Settings.defaultFontAsset = FontBundle.TMP;
            var all = Resources.FindObjectsOfTypeAll<TMPro.TMP_Text>();
            foreach (var t in all) FontBundle.ApplyTo(t);
            Log($"[FontBundle] swapped {all.Length} TMP labels");
        }

        internal static void Debug_ProbeTMPRuntime()
        {
            try {
                Plugin.L.LogInfo($"[Runtime] unity={Application.unityVersion} platform={Application.platform}");
                TMPro.TMP_FontAsset def = null;
                try { def = TMPro.TMP_Settings.defaultFontAsset; } catch {}
                Plugin.L.LogInfo("[Runtime] TMP_Settings.defaultFontAsset=" + (def ? def.name : "<null>"));

                var fas = Resources.FindObjectsOfTypeAll<TMPro.TMP_FontAsset>();
                var txts = Resources.FindObjectsOfTypeAll<TMPro.TMP_Text>();
                Plugin.L.LogInfo("[Runtime] TMP_FontAsset count=" + (fas?.Length ?? 0));
                Plugin.L.LogInfo("[Runtime] TMP_Text     count=" + (txts?.Length ?? 0));

                int ours=0, other=0;
                for (int i=0;i<(txts?.Length ?? 0);i++)
                {
                    var t = txts[i];
                    if (!t) continue;
                    if (TMP != null && t.font == TMP) ours++; else other++;
                }
                Plugin.L.LogInfo($"[Runtime] TMP_Text using ours={ours} other={other}");
                Plugin.L.LogInfo($"[Runtime] BundleReady Text={(Legacy?Legacy.name:"-")} TMP={(TMP?TMP.name:"-")} Mat={(TMPMat?TMPMat.name:"-")}");
            } catch (System.Exception ex) { Plugin.L.LogError("[Runtime] Probe EX: " + ex.Message); }
        }


        // สร้าง label ชั่วคราวด้วยฟอนต์ bundle ของเรา (พิสูจน์การเรนเดอร์แบบแยกเดี่ยว)
        internal static void Debug_SpawnProofLabel()
        {
            try {
                if (TMP == null) { Plugin.L.LogError("[FontDebug] SpawnProofLabel: TMP=null (bundle not ready)"); return; }

                var goCanvas = new GameObject("GBZLLE_FontProofCanvas");
                var canvas = goCanvas.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                goCanvas.AddComponent<UnityEngine.UI.CanvasScaler>();
                goCanvas.AddComponent<UnityEngine.UI.GraphicRaycaster>();

                var goTxt = new GameObject("ProofText");
                goTxt.transform.SetParent(goCanvas.transform, false);
                var txt = goTxt.AddComponent<TMPro.TextMeshProUGUI>();
                txt.text = "GBZLLE ✓ ไทยทดสอบ ABC 123";
                txt.font = TMP;
                if (TMPMat != null) txt.fontSharedMaterial = TMPMat;
                txt.fontSize = 32;
                txt.alignment = TMPro.TextAlignmentOptions.TopLeft;
                txt.enableWordWrapping = false;

                var rt = (RectTransform)txt.transform;
                rt.anchorMin = new Vector2(0, 1); rt.anchorMax = new Vector2(0, 1);
                rt.pivot = new Vector2(0, 1); rt.anchoredPosition = new Vector2(16, -16);

                Plugin.L.LogInfo("[FontDebug] Spawned proof label using bundle TMP=" + TMP.name + " mat=" + (TMPMat ? TMPMat.name : "<null>"));
            } catch (Exception ex) { Plugin.L.LogError("[FontDebug] SpawnProofLabel EX: " + ex.Message); }
        }

                // === Diagnostics: สรุปสถานะฟอนต์/แมทฯ + รายการ asset ในบันเดิล ===
        public static void DumpDiagnostics(BepInEx.Logging.ManualLogSource log = null)
        {
            var L = log ?? Plugin.L;
            try
            {
                // สถานะรวม
                L?.LogInfo($"[FontDiag] IsReadyText={IsReadyText} IsReadyTMP={IsReadyTMP}");
                L?.LogInfo($"[FontDiag] Legacy={(Legacy ? Legacy.name : "-")} TMP={(TMP ? TMP.name : "-")} Mat={(TMPMat ? TMPMat.name : "-")}");

                // รายการ asset ทั้งหมดในบันเดิล (ถ้ามี)
                try
                {
                    var names = (_ab != null ? _ab.GetAllAssetNames() : null);
                    L?.LogInfo($"[FontDiag] BundleLoaded={(_ab != null)} Names={(names != null ? names.Length : 0)}");
                    if (names != null)
                    {
                        int cntTMP = 0, cntMat = 0, cntMatTMP = 0, cntFont = 0, cntTextAsset = 0, cntOther = 0;
                        foreach (var n in names)
                        {
                            UnityEngine.Object o = null;
                            try { o = _ab.LoadAsset(n); } catch { }

                            string typeName = o ? o.GetType().FullName : "<null>";
                            string tag = "Other";

                            if (o is TMPro.TMP_FontAsset) { tag = "TMP_FontAsset"; cntTMP++; }
                            else if (o is Material m)
                            {
                                cntMat++;
                                var sh = m && m.shader ? m.shader.name : "<null>";
                                if (!string.IsNullOrEmpty(sh) && sh.IndexOf("TextMeshPro", System.StringComparison.OrdinalIgnoreCase) >= 0)
                                { cntMatTMP++; tag = "Material:TMP(" + sh + ")"; }
                                else tag = "Material:" + sh;
                            }
                            else if (o is Font)       { tag = "Font";      cntFont++; }
                            else if (o is TextAsset)  { tag = "TextAsset";  cntTextAsset++; }
                            else                      { cntOther++; }

                            L?.LogInfo($"[FontDiag] {n}  type={typeName}  tag={tag}");
                        }
                        L?.LogInfo($"[FontDiag] summary: TMP={cntTMP} Mat={cntMat} Mat(TMP)={cntMatTMP} Font={cntFont} TextAsset={cntTextAsset} Other={cntOther}");
                    }
                }
                catch { }

                // รายละเอียดของวัสดุที่เลือกใช้กับ TMP (เชดเดอร์/คีย์เวิร์ด/เทกซ์เจอร์)
                try
                {
                    if (TMPMat != null)
                    {
                        L?.LogInfo($"[MatDiag] name={TMPMat.name} shader={(TMPMat.shader ? TMPMat.shader.name : "<null>")} rq={TMPMat.renderQueue}");
                        try
                        {
                            var kws = TMPMat.shaderKeywords ?? System.Array.Empty<string>();
                            L?.LogInfo("[MatDiag] keywords=" + string.Join(",", kws));
                        } catch {}

                        try
                        {
                            foreach (var prop in TMPMat.GetTexturePropertyNames())
                            {
                                var t = TMPMat.GetTexture(prop);
                                if (t != null) L?.LogInfo("[MatDiag] tex " + prop + "=" + t.name);
                            }
                        } catch {}
                    }
                    else L?.LogInfo("[MatDiag] Mat=<null>");
                }
                catch { }

                // รายละเอียดจาก TMP_FontAsset (atlas ฯลฯ)
                try
                {
                    if (TMP != null)
                    {
                        L?.LogInfo("[TMPDiag] material=" + (TMP.material ? TMP.material.name : "<null>"));
                        try { L?.LogInfo("[TMPDiag] atlasTextures.len=" + (TMP.atlasTextures != null ? TMP.atlasTextures.Length : 0)); } catch {}
                        try { L?.LogInfo("[TMPDiag] faceInfo=" + TMP.faceInfo.familyName + " " + TMP.faceInfo.styleName); } catch {}
                    }
                    else L?.LogInfo("[TMPDiag] TMP=<null>");
                }
                catch { }
            }
            catch (System.Exception ex)
            {
                L?.LogError("[FontDiag] EX: " + ex.Message);
            }
        }

    }



    static class LatePatches
    {
        public static void TryPatchLocalizedTMP(Harmony h)
        {
            var t = AccessTools.TypeByName("BokuMono.LocalizedTextMeshPro");
            if (t == null) { Log("[Patch] Type not found: BokuMono.LocalizedTextMeshPro"); return; }

            // ลองหาเมธอดที่ถูกเรียกตอน component ทำงาน
            var m = AccessTools.Method(t, "OnEnable")
                    ?? AccessTools.Method(t, "Awake")
                    ?? AccessTools.Method(t, "Start");
            if (m == null) { Log("[Patch] No method to patch on LocalizedTextMeshPro"); return; }

            var postfix = new HarmonyMethod(typeof(LatePatches).GetMethod(nameof(LocalizedTMP_Postfix),
                            BindingFlags.Static | BindingFlags.NonPublic));
            h.Patch(m, postfix: postfix);
            Log($"[Patch] Patched {t.FullName}.{m.Name}");
        }

        // ไม่อ้าง BokuMono โดยตรง ใช้ object แทน
        static void LocalizedTMP_Postfix(object __instance)
        {
            try
            {
                // พยายามดึง TMP_Text จากคอมโพเนนต์ปลายทาง
                var mb = __instance as UnityEngine.MonoBehaviour;
                TMPro.TMP_Text tmp = null;

                if (mb != null) tmp = mb.GetComponent<TMPro.TMP_Text>();

                // ถ้าคอมโพเนนต์ห่อ TMP ไว้ใน field ชื่อ "text" ให้ลองผ่าน Traverse
                if (tmp == null)
                {
                    var tr = Traverse.Create(__instance);
                    tmp = tr.Property("text")?.GetValue<TMPro.TMP_Text>()
                    ?? tr.Field("text")?.GetValue<TMPro.TMP_Text>();
                }

                if (tmp != null) FontBundle.ApplyTo(tmp);
            }
            catch (System.Exception e) { Log($"[Patch] LocalizedTMP_Postfix error: {e}"); }
        }
    }


    [HarmonyPatch(typeof(TMPro.TMP_Text), "set_font")]
    static class Hook_TMP_Text_set_font
    {
        // ไม่มี Prefix เพื่อหยุด log ตอนเซ็ตค่า

        static void Postfix(TMPro.TMP_Text __instance)
        {
            try
            {
                if (__instance == null) return;
                var go = __instance.gameObject;
                if (go == null) return;

                // เราดูแลเฉพาะ ToastText
                if (!string.Equals(go.name, "ToastText", StringComparison.OrdinalIgnoreCase)) return;

                // ใช้เฉพาะฟอนต์จากบันเดิลเท่านั้นตามกฎ
                if (!FontBundle.IsReadyTMP || FontBundle.TMP == null) return;

                // บังคับเฉพาะเมื่อยังไม่ใช่ฟอนต์ของเรา เพื่อลดการเซ็ตซ้ำ
                if (__instance.font != FontBundle.TMP)
                {
                    __instance.font = FontBundle.TMP;
                    try
                    {
                        if (FontBundle.TMPMat != null)
                            __instance.fontSharedMaterial = FontBundle.TMPMat;
                    }
                    catch {}
                }
            }
            catch {}
        }
    }



    [HarmonyPatch]
    static class Hook_AB_LoadAsset_name
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            var flags = BindingFlags.Instance | BindingFlags.Public;
            return typeof(AssetBundle).GetMethods(flags)
                .Where(m => m.Name == "LoadAsset"
                            && !m.IsGenericMethodDefinition   // ตัด generic ออก
                            && m.ReturnType == typeof(UnityEngine.Object))
                .Where(m => {
                    var p = m.GetParameters();
                    return p.Length == 1 && p[0].ParameterType == typeof(string);
                });
        }

        static void Postfix(string name, ref UnityEngine.Object __result)
        {
            try
            {
                string typeName = "<null>";
                if (__result != null)
                {
                    try { typeName = __result.GetIl2CppType().FullName; }
                    catch { typeName = __result.GetType().FullName; }
                }
                Plugin.L.LogInfo("[Hook] AssetBundle.LoadAsset(name) " + name + " => " + typeName);

                // (ออปชัน) ถ้าบันเดิลไม่คืนของ ลองให้ FontBundle จ่ายของตามชื่อ
                if (__result == null && GBZLLEMods.FontBundle.TryProvideByName(name, out var supplied))
                    __result = supplied;
            }
            catch { }
        }
    }

    public class Tk_Placer : MonoBehaviour
    {

        private Transform _cachedPlayer;   // จำ player ที่หาเจอครั้งล่าสุด

        // anchor ของผู้เล่นที่ “ขยับจริง”
        private Transform _playerAnchor;
        private Vector3   _prevPlayerPos;
        private Vector3   _smoothedFwd = Vector3.forward;

        // คำใบ้ชื่อกระดูก/โหนดที่ใช้เป็น anchor
        private static readonly string[] PlayerAnchorHints = {
            "hips","pelvis","root","center","spine","hip","bip01","armature"
        };

        // โหนดที่สื่อว่าเป็น "เท้า"
        private static readonly string[] FeetAnchorHints = {
            "foot_l","foot_r","ankle_l","ankle_r","toe_l","toe_r",
            "foot","ankle","toe"
        };

        // หาโหนดเท้าที่ต่ำสุด (world Y ต่ำสุด) ใต้ player root
        private Transform GuessFeetAnchor(Transform playerRoot)
        {
            if (playerRoot == null) return null;
            Transform[] all = playerRoot.GetComponentsInChildren<Transform>(true);
            Transform best = null; float bestY = float.PositiveInfinity;
            for (int i = 0; i < all.Length; i++)
            {
                var t = all[i]; if (t == null) continue;
                string n = t.name.ToLowerInvariant();
                bool looksFeet = false;
                for (int k = 0; k < FeetAnchorHints.Length; k++)
                    if (n.Contains(FeetAnchorHints[k])) { looksFeet = true; break; }
                if (!looksFeet) continue;
                float y = t.position.y;
                if (y < bestY) { bestY = y; best = t; }
            }
            return best ?? playerRoot;
        }


        // อ่านตำแหน่งเท้า + ประมาณพื้นใต้เท้า + yaw ตามทิศผู้เล่น
        private bool TryGetFootGroundSnap(Transform player, out Vector3 footXZ, out float floorY, out float yawBaseDeg)
        {
            footXZ = default;
            floorY = 0f;
            yawBaseDeg = 0f;

            if (player == null) return false;

            // หาโหนดเท้าที่ต่ำสุด (ข้อเท้า/เท้า)
            Transform feet = GuessFeetAnchor(player);
            Vector3 footPos = (feet != null ? feet.position : player.position);

            // ทิศหน้าพื้นฐาน (จาก GetPlayerPose)
            Vector3 basisPos, basisFwd;
            if (!GetPlayerPose(player, out basisPos, out basisFwd))
                return false;

            yawBaseDeg = Mathf.Atan2(basisFwd.x, basisFwd.z) * Mathf.Rad2Deg;

            // ยิง ray ลงหา "พื้น" ปกติ
            float rayFloorY;
            {
                Vector3 probe = footPos + Vector3.up * FOOT_RAY_UP;
                RaycastHit h;
                if (RaycastGroundOnly(probe,
                                    Vector3.down,
                                    FOOT_RAY_RANGE + FOOT_RAY_UP,
                                    out h))
                {
                    rayFloorY = h.point.y;
                }
                else
                {
                    float ceilTmp;
                    GetVerticalBoundsAtXZ(
                        new Vector3(footPos.x, footPos.y, footPos.z),
                        out rayFloorY,
                        out ceilTmp
                    );
                }
            }

            // *** HOUSE FIX ***
            // ถ้า raycast เจอพื้นต่ำกว่าตำแหน่งเท้าเยอะมาก (เช่น พื้นบ้านหนา/มีชั้นล่างลึก)
            // เราจะถือว่าพื้นจริงคือระดับกระดูกเท้าเอง - offset เล็กน้อย
            float diff = footPos.y - rayFloorY;
            if (diff > FOOT_FLOOR_OVERRULE_THRESH)
            {
                // พื้นอยู่แทบจะตรงเท้าเลย -> ใช้เท้า - offset ประมาณพื้น
                floorY = footPos.y - FOOT_SOLE_OFFSET;
            }
            else
            {
                // เคสปกติ (เช่น กลางแจ้ง/ฟาร์ม) ใช้ raycast ปกติ
                floorY = rayFloorY;
            }

            // snap XZ ให้เข้ากริด
            footXZ = new Vector3(
                Mathf.Round(footPos.x / GRID) * GRID,
                0f,
                Mathf.Round(footPos.z / GRID) * GRID
            );

            return true;
        }

        // ประเมินความสูงตัวละครจาก bounds ของ SkinnedMeshRenderer
        private float EstimatePlayerHeight(Transform player)
        {
            // fallback ถ้าวัดไม่ได้ สมมุติคนสูงราว ๆ 1.6 เมตร
            float h = 1.6f;
            if (player == null) return h;

            try
            {
                // หา skinned mesh (ตัวโมเดลคนจริง)
                var smr = player.GetComponentInChildren<SkinnedMeshRenderer>(true);
                if (smr != null)
                {
                    var b = smr.bounds;
                    float sizeY = b.size.y;
                    if (sizeY > 0.5f) // กันค่าเพี้ยน
                        h = sizeY;
                }
            }
            catch { }

            return h;
        }


        public Tk_Placer(IntPtr ptr) : base(ptr) {}

        public Tk_Placer() : base(ClassInjector.DerivedConstructorPointer<Tk_Placer>())
        {
            ClassInjector.DerivedConstructorBody(this);
        }

        // ===== Area allow-list =====
        // ชื่อ type ที่ "สื่อว่าเป็นฟาร์ม/แปลง"
        private static readonly string[] FARM_AREA_TYPE_HINTS = { "FieldArea", "Pasture", "Farm" };
        private static readonly string[] FARM_AREA_NAME_HINTS = { "farm", "pasture", "field_00000002", "farm_grd", "畑", "牧場" };
        private static readonly string[] TOWN_AREA_NAME_HINTS = { "town","bazaar","market","village","city","square" };

        // ชื่อ type ที่ "ตัดออก" (เมือง/บาซาร์)
        private static readonly string[] EXCLUDE_AREA_TYPE_HINTS = {
            "BazaarFieldArea", "Bazaar", "Town", "Village", "City"
        };

        // ดึงชื่อ type ของคอมโพเนนท์ให้ได้ใน IL2CPP
        private static string TypeNameOf(MonoBehaviour mb)
        {
            if (mb == null) return "";
            try {
                var il2 = mb.GetIl2CppType();
                if (il2 != null && !string.IsNullOrEmpty(il2.FullName)) return il2.FullName;
            } catch {}
            try {
                var rt = mb.GetType();
                if (rt != null && !string.IsNullOrEmpty(rt.FullName)) return rt.FullName;
            } catch {}
            return mb.ToString() ?? "";
        }

        // มีคอมโพเนนท์ที่สื่อว่าเป็น "ฟาร์ม/แปลง" อยู่ใกล้ผู้เล่นหรือไม่
        private bool IsFarmAreaNear(Transform player, float radius = 16f)
        {
            if (player == null) return false;

            var cols = Physics.OverlapSphere(player.position, radius, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Collide);
            for (int i = 0; i < cols.Length; i++)
            {
                var tr = cols[i]?.transform;
                for (int up = 0; tr != null && up < 4; up++, tr = tr.parent)
                {
                    var mbs = tr.GetComponents<MonoBehaviour>();

                    // 0) ชื่อโหนดเองบอกเขตพื้นที่หรือไม่
                    string trName = tr.name.ToLowerInvariant();
                    for (int e = 0; e < TOWN_AREA_NAME_HINTS.Length; e++)
                        if (trName.Contains(TOWN_AREA_NAME_HINTS[e])) return false; // เมือง — ห้าม
                    for (int f = 0; f < FARM_AREA_NAME_HINTS.Length; f++)
                        if (trName.Contains(FARM_AREA_NAME_HINTS[f])) return true;  // ฟาร์ม — อนุญาต

                    for (int k = 0; k < mbs.Count; k++)
                    {
                        string tn = TypeNameOf(mbs[k]);
                        if (string.IsNullOrEmpty(tn)) continue;

                        // 1) ตัดเคสเมือง/บาซาร์ตามชนิด
                        bool exclude = false;
                        for (int e = 0; e < EXCLUDE_AREA_TYPE_HINTS.Length; e++)
                            if (tn.IndexOf(EXCLUDE_AREA_TYPE_HINTS[e], StringComparison.OrdinalIgnoreCase) >= 0) { exclude = true; break; }
                        if (exclude) return false;

                        // 2) ฟาร์ม/ทุ่ง ตามชนิด (ตัด FieldManager/FieldRoot ออกไปแล้ว)
                        for (int f = 0; f < FARM_AREA_TYPE_HINTS.Length; f++)
                            if (tn.IndexOf(FARM_AREA_TYPE_HINTS[f], StringComparison.OrdinalIgnoreCase) >= 0)
                                return true;
                    }

                }
            }
            return false;
        }

        // อนุญาตให้ "แสดงไฮไลท์" หรือไม่ — House หรือ Farm เท่านั้น
        private bool IsTownScene()
        {
            var n = ActiveSceneName().ToLowerInvariant();
            // ชื่อฉากที่สื่อว่าเป็น “เมือง/บาซาร์”
            return n.Contains("town") || n.Contains("bazaar") || n.Contains("market") ||
                n.Contains("village") || n.Contains("city") || n.Contains("square");
        }

        private bool IsFarmScene()
        {
            var n = ActiveSceneName().ToLowerInvariant();
            // ชื่อฉากที่สื่อว่าเป็น “ฟาร์ม/แปลง”
            return n.Contains("farm") || n.Contains("field") || n.Contains("pasture");
        }

        private bool IsAllowedArea(Transform player)
        {
            // อนุญาตแบบ "positive-match เท่านั้น"
            if (IsHouseScene()) return true;      // บ้าน
            if (IsFarmScene()) return true;       // ชื่อฉากบ่งว่าฟาร์ม (เผื่อมี)
            // ตรวจรอบตัวผู้เล่นแบบเข้ม: ต้องพบชื่อโหนดฟาร์มจริง ๆ เท่านั้น
            return IsFarmAreaNear(player);        // ไม่พบ = ห้าม ⇒ เมืองจะถูกปฏิเสธ
        }


        // state
        private bool _debugMarkers = false;
        private bool _placing;
        private GameObject _ghost;
        private float _yaw;
        private readonly List<GameObject> _spawned = new List<GameObject>();
        private bool _loaded;
        private bool _forceAllowEverywhere;
        private int _renderLayer = 0;

        // กันเกมค้างตอนยังอยู่หน้าเมนู/ก่อนตัวละครเกิด
        private bool  _inGameplay = false;      // flip เป็น true หลังจากเราเจอ player จริงครั้งแรก
        private float _nextPlayerProbeTime = 0f; // throttle การหา player ระหว่างเมนู เพื่อไม่สแกนทุกเฟรม


        // --- UI / Toast / Ghost tint ---
        private float _ghostFlashRedUntil = 0f;
        private Material _ghostMat;
        private readonly Color _ghostCyan = new Color(0f, 0.8f, 1f, 0.35f);
        private readonly Color _ghostRed  = new Color(1f, 0.2f, 0.1f, 0.55f);

        // ---------- Toast HUD state (TMP version) ----------
        private string _toastText  = "";
        private Color  _toastColor = Color.white;
        private float  _toastUntil = 0f;

        // ---- ToastSync logging (state change only) ----
        private static bool __toastLog_prevVisible;
        private static float __toastLog_prevUntil;
        private static string __toastLog_prevText;

        private GameObject        _toastGO;
        private Canvas            _toastCanvas;
        private Image             _toastBG;
        private TextMeshProUGUI   _toastTMP;

        // สำเนาสไตล์ HUD ของเกมจริง เพื่อให้ข้อความเราใช้ฟอนต์/แมททีเรียลเดียวกัน
        private TMP_FontAsset _tmpFontFromHUD;
        private Material      _tmpMatFromHUD;

        // Fallback style สำหรับ OnGUI debug (เราจะยังเก็บไว้ได้)
        private GUIStyle _toastStyle;

        // ==== HUD font/material cache for Toast ===================================
        // เราจะจำฟอนต์และแมทฯ ของ HUD หลักของเกมไว้ที่นี่
        // เพื่อให้ข้อความ toast ใช้ฟอนต์เดียวกัน (รองรับตัวอักษรไทย/JP) 
        // และใช้ material เดิมของ HUD (shader เดิม) เวลาวาดบน Canvas
        private Font _hudFont;
        private Material _hudMat;

        // ฟอนต์สำรองจาก OS (เอาไว้ generate dynamic font ถ้าเราขโมยฟอนต์ HUD ไม่ได้)
        // ลิสต์นี้เรียงจากฟอนต์ที่มักมี glyph เอเชีย ไปจนถึง fallback อังกฤษทั่วไป
        private static readonly string[] HUD_FONT_CANDIDATES = new string[]
        {
            "Noto Sans Thai",
            "Noto Sans CJK JP",
            "Noto Sans CJK KR",
            "Noto Sans CJK SC",
            "Noto Sans CJK TC",
            "Arial Unicode MS",
            "Arial"
        };



        // --- Default template preload ---
        private const string DEFAULT_TEMPLATE_NAME = "farm_obj_1030"; // renderers=2

        // --- Rotate & Vertical Adjust (Q/E + Z/C) ---
        private float _ghostYOffset = 0f;

        // ความเร็วหมุน Q/E
        private const float ROTATE_SPEED_DEG = 300f;

        // ระยะปรับขึ้นลง Z/C ต่อวินาที (เมตรต่อวินาที)
        private const float YADJUST_SPEED    = 1.2f;

        // ระยะกันจม/กันชนเพดาน
        private const float HEIGHT_MARGIN    = 0.02f;
        private const float GHOST_HALF_H     = 0.025f; // cube สูง ~0.05f => ครึ่งหนึ่ง
        private const float FAKE_CEIL_SPAN   = 0.14f;  // ถ้าเพดานตรวจไม่เจอ ให้เผื่อ headroom ~14cm


        // --- Foot-anchor (ติดเท้า) ---
        private const float FOOT_OFFSET_FORWARD = 0.12f; // ยื่นไปหน้าเท้าเล็กน้อย
        private const float FOOT_RAY_UP         = 1.2f;  // ยิงจากเหนือเท้า
        private const float FOOT_RAY_RANGE      = 4.0f;  // ระยะยิงลงหา ground

        // --- interior floor hack ---
        // ถ้า collider พื้นที่ raycast เจอ อยู่ต่ำกว่าตำแหน่งเท้าจริงเกินค่าหนึ่ง
        // แปลว่าเราอยู่ในบ้านที่พื้นมีคอลลิเดอร์ชั้นล่างหนา/หลอก
        // => ให้ใช้ระดับกระดูกเท้าแทน (ลบ offset เล็กน้อยให้ตรงพื้น)
        private const float FOOT_FLOOR_OVERRULE_THRESH = 0.5f; // ต่างเกินครึ่งเมตร = ผิดปกติ
        private const float FOOT_SOLE_OFFSET = 0.06f;          // ระยะจากกระดูกเท้าลงมาถึงพื้นจริงโดยประมาณ



        // --- Consume game inputs while placing (best-effort) ---
        private bool _consumeQEInputs = true;




        // --- Placement stabilizer ---
        private const float CAMERA_MAX    = 1200f;   // ระยะ raycast กล้อง
        private const float GRID = 0.25f;
        // ระยะ “หน้าตัวละคร”
        private const float FRONT_STEP = 0.95f;
        private const float STABLE_RADIUS = 0.18f;
        private bool _hasStablePos;
        private Vector3 _lastStablePos;
        private float _lastYawForStable = 0f;

        // (removed duplicate declarations; these fields are already declared in the main // state block)

        // (removed duplicate DEFAULT_TEMPLATE_NAME)

        // รายชื่อที่จะไม่ใช้เป็นตำแหน่งวาง (เพิ่มไทยไว้แล้ว)
        private static readonly string[] _noPlaceNames = {
            "door","doorframe","entrance","entry","gate","portal","warp","load","scene",
            "trigger","teleport","transition",
            "ประตู","singleton","manager","make","maker","avatar"
        };

        private static bool NameLooksBanned(Transform t)
        {
            if (t == null) return false;
            string ln = t.name.ToLowerInvariant();
            for (int i = 0; i < _noPlaceNames.Length; i++)
                if (ln.Contains(_noPlaceNames[i])) return true;
            return false;
        }

        private static bool NameLooksBannedDeep(Transform t, int up = 6)
        {
            for (var cur = t; cur != null && up-- > 0; cur = cur.parent)
                if (NameLooksBanned(cur)) return true;
            return false;
        }

        private bool TryGetFrontPlacement(Transform player, out Vector3 pos, out Quaternion rot)
        {
            pos = default; rot = Quaternion.identity;
            if (player == null) return false;

            Vector3 basisPos, basisFwd;
            if (!GetPlayerPose(player, out basisPos, out basisFwd)) return false;

            Vector3 fwd = basisFwd.normalized;
            Vector3 target = basisPos + fwd * Mathf.Max(FRONT_STEP, GRID * 2f);

            // snap ให้ตรงกริดบนระนาบ XZ เท่านั้น
            target.x = Mathf.Round(target.x / GRID) * GRID;
            target.z = Mathf.Round(target.z / GRID) * GRID;

            // ปัก Y ให้เกาะพื้นจริง ณ XZ เป้าหมายเสมอ (กัน ghost จม/ลอยตั้งแต่เปิดโหมด)
            {
                float floorY, ceilY;
                GetVerticalBoundsAtXZ(new Vector3(target.x, basisPos.y + 3f, target.z), out floorY, out ceilY);
                target.y = floorY + GHOST_HALF_H + HEIGHT_MARGIN;

            }

            // หมุนตามทิศหน้า + offset จาก Q/E
            float yaw = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
            rot = Quaternion.Euler(0f, yaw + _yaw, 0f);

            // อัปเดตจุดเสถียร
            _lastStablePos = target;
            _hasStablePos  = true;
            _lastYawForStable = yaw;

            pos = target;
            return true;
        }







        private bool TryGetPlacementFromCamera(Camera cam, out Vector3 pos)
        {
            pos = default;
            if (cam == null) return false;

            var ray  = cam.ScreenPointToRay(new Vector3(Screen.width * 0.5f, Screen.height * 0.5f, 0f));
            var hits = Physics.RaycastAll(ray, CAMERA_MAX, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (hits == null || hits.Length == 0) return false;

            float bestScore = float.PositiveInfinity;
            Vector3 best    = default;

            for (int i = 0; i < hits.Length; i++)
            {
                var h  = hits[i];
                var tr = h.collider ? h.collider.transform : h.transform;
                if (tr == null) continue;

                if (tr.name.StartsWith("Tk_", StringComparison.OrdinalIgnoreCase)) continue;
                if (LooksLikePlayerOrAnimal(tr)) continue;
                if (NameLooksBannedDeep(tr)) continue;

                // ให้ผิวราบได้คะแนนดีกว่า
                var cand = h.point;
                cand.x = Mathf.Round(cand.x / GRID) * GRID;
                cand.z = Mathf.Round(cand.z / GRID) * GRID;

                float s = h.distance + (1f - Mathf.Clamp01(h.normal.y));
                if (s < bestScore) { bestScore = s; best = cand; }
            }

            if (bestScore == float.PositiveInfinity) return false;

            // *** สำคัญ: ถ้าเคยมีตำแหน่งเสถียร ให้ "คงค่า Y เดิมไว้" ***
            if (_hasStablePos) best.y = _lastStablePos.y;

            // กันสั่นเล็กน้อย (เฉพาะ XZ)
            if (_hasStablePos)
            {
                Vector3 blend = _lastStablePos;
                blend.x = Mathf.Lerp(blend.x, best.x, 0.35f);
                blend.z = Mathf.Lerp(blend.z, best.z, 0.35f);
                blend.y = best.y; // คง y ตามบรรทัดบน
                best = blend;
            }

            _lastStablePos = best; _hasStablePos = true;
            pos = best;
            return true;
        }


        private string _lastCamName = "-";

        private string _sceneNameCache = "";
        // options
        private bool _hud = true;
        private bool _placeAsTrigger = false;
        private bool _makeStatic = true;

        // template from scene
        private GameObject _basketTemplate;
        private static readonly string[] BasketHints = { "basket", "L_basket", "StorageBasket", "ตะกร้า" };

        // -------- helpers: scene & camera --------
        private string ActiveSceneName()
        {
            var s = SceneManager.GetActiveScene().name;
            return s == null ? "" : s;
        }

        // ตรวจว่า "ตอนนี้คือพื้นที่ในบ้าน/อินทีเรียร์จริงไหม?"
        private bool IsHouseScene()
        {
            // 0) ถ้าเป็นฉากเมนู/ตัวโหลด (เช่น SceneLauncher, title ฯลฯ)
            //    ห้ามมองว่าเป็นบ้านเด็ดขาด ไม่ว่า _inGameplay จะกลายเป็น true แล้วก็ตาม
            //    เหตุผล: กันไม่ให้ LoadPlaced() รันตอนเกมยังอยู่หน้าเมนู → กันเกมค้าง
            string sceneLower = ActiveSceneName().ToLowerInvariant();
            if (sceneLower.Contains("launcher") ||
                sceneLower.Contains("title") ||
                sceneLower.Contains("boot"))
            {
                return false;
            }

            // 1) ถ้ายังไม่เข้าสู่เกมเพลย์จริง (ยังไม่ได้โหลดเซฟ/ผู้เล่นตัวจริง)
            //    ก็ยังไม่ใช่บ้านอยู่ดี
            if (!_inGameplay)
                return false;

            // 2) โหมด override debug
            if (_forceAllowEverywhere)
                return true;

            // 3) ถ้าชื่อซีนชัดเจนว่าเป็นบ้าน/ห้อง ให้ผ่านเลย
            if (sceneLower.Contains("house") ||
                sceneLower.Contains("home") ||
                sceneLower.Contains("interior") ||
                sceneLower.Contains("room"))
            {
                return true;
            }

            // 4) เฮูริสติกเชิงฟิสิกส์:
            //    วัดช่องว่างพื้น→เพดาน รอบตัวผู้เล่นจริง
            Transform p = FindPlayer();
            if (p == null)
                return false;

            float floorY;
            float ceilY;
            GetVerticalBoundsAtXZ(p.position, out floorY, out ceilY);

            float span = ceilY - floorY;
            // ในบ้านมักจะมีเพดานค่อนข้างต่ำ (เช่น < ~3.2m)
            if (span > 0.5f && span < 3.2f)
                return true;

            // อื่น ๆ = ไม่ใช่บ้าน (เช่น กลางแจ้ง ฟาร์ม เมือง)
            return false;
        }











        private int PopCount(int x) { unchecked { x = x - ((x >> 1) & 0x55555555);
        x = (x & 0x33333333) + ((x >> 2) & 0x33333333);
        return (((x + (x >> 4)) & 0x0F0F0F0F) * 0x01010101) >> 24; } }

        private Camera GetActiveCamera()
        {
            // 1) main กล้องที่มองเห็นโลกจริง (ไม่ใช่ mask=0)
            var cam = Camera.main;
            if (cam != null && cam.enabled && cam.cullingMask != 0) return cam;

            // 2) เลือกกล้องที่ enabled, cullingMask != 0, และไม่ใช่ UI เป็นหลัก
            Camera best = null;
            float bestScore = float.NegativeInfinity;

            foreach (var c in GameObject.FindObjectsOfType<Camera>())
            {
                if (c == null || !c.enabled) continue;
                if (c.cullingMask == 0) continue; // ตัดกล้อง manager ที่ไม่วาดอะไร

                // ลดน้ำหนักกล้อง UI ทั้งจากชื่อและจากการครอบ UI layer คร่าว ๆ
                bool looksUI = c.name.IndexOf("UI", StringComparison.OrdinalIgnoreCase) >= 0;
                float score = c.depth + (looksUI ? -1000f : 0f); // กล้องลึกกว่าน่าจะใช้งานอยู่
                if (score > bestScore) { bestScore = score; best = c; }
            }
            return best;
        }

        private int ChooseBestRenderLayer(Camera cam)
        {
            int mask = cam != null ? cam.cullingMask : ~0;
            if ((mask & (1 << 0)) != 0) return 0; // Default most common
            int[] avoid = { 2, 4, 5 }; // IgnoreRaycast, Water, UI
            for (int bit = 0; bit < 32; bit++)
            {
                if (((mask >> bit) & 1) == 0) continue;
                bool bad = false; for (int i = 0; i < avoid.Length; i++) if (bit == avoid[i]) { bad = true; break; }
                if (!bad) return bit;
            }
            for (int bit = 0; bit < 32; bit++) if (((mask >> bit) & 1) != 0) return bit;
            return 0;
        }
        // >>> helper: pick a layer that the current camera can actually see

        private bool LooksLikePlayerOrAnimal(Transform t)
        {
            if (t == null) return false;
            string n = t.root.name.ToLowerInvariant();
            if (n.Contains("charaplayer") || n.Contains("player") || n.Contains("npc") ||
                n.Contains("animal") || n.Contains("pet") || n.Contains("dog") || n.Contains("cat"))
                return true;
            if (t.GetComponentInParent<Animator>() != null) return true;
            return false;
        }

        // ใหม่: ไว้ “ตัดเพ็ท/สัตว์” โดยไม่ตัดผู้เล่น
        private static bool LooksLikePetOrAnimal(Transform t)
        {
            if (t == null) return false;
            string n = t.root.name.ToLowerInvariant();
            if (n.Contains("animal") || n.Contains("pet") || n.Contains("dog") || n.Contains("cat"))
                return true;
            // บางเกมจะมี prefix anml_ หรือ pet_ ที่ชื่อ object
            string self = t.name.ToLowerInvariant();
            if (self.Contains("animal") || self.Contains("pet") || self.Contains("dog") || self.Contains("cat") ||
                self.StartsWith("anml_") || self.StartsWith("pet_"))
                return true;
            return false;
        }


        // หา “มนุษย์” ใกล้จุดกึ่งกลางจอ โดยคืนค่าเป็น Transform ของ Animator เอง
        // (ไม่ใช้ .root อีกต่อไป เพื่อไม่ให้เด้งไปที่ Singleton/Manager ของฉาก)
        private Transform FindLikelyHumanoidNearScreenCenter()
        {
            Camera cam = GetActiveCamera();
            if (cam == null) return null;

            var anims = GameObject.FindObjectsOfType<Animator>();
            Transform best = null;
            float bestScore = float.PositiveInfinity;
            Vector2 center = new Vector2(0.5f, 0.5f);

            for (int i = 0; i < anims.Length; i++)
            {
                var cand = anims[i]?.transform;
                if (cand == null) continue;

                // ตัดชื่อที่เป็นประตู/ห้อง/ตัวจัดการระบบในสายพ่อแม่ออกก่อน
                if (NameLooksBannedDeep(cand, 6)) continue;

                // ต้องมี SkinnedMeshRenderer ในสายลูก (ยืนยันว่าเป็นตัวละครจริง)
                if (cand.GetComponentInChildren<SkinnedMeshRenderer>(true) == null) continue;

                Vector3 vp = cam.WorldToViewportPoint(cand.position);
                if (vp.z <= 0f) continue;

                float d = (new Vector2(vp.x, vp.y) - center).sqrMagnitude;

                string nm = cand.name.ToLowerInvariant();
                // บูสต์ถ้าชื่อสื่อว่าคือผู้เล่น
                if (nm.Contains("player") || nm.Contains("chara") || nm.Contains("hero") || nm.Contains("mc"))
                    d *= 0.25f;

                // ถ้าสายพ่อแม่มีคำว่า singleton/manager ให้ลงโทษหนักๆ
                var p = cand;
                bool managerish = false;
                for (int up = 0; up < 4 && p != null; up++, p = p.parent)
                {
                    string pn = p.name.ToLowerInvariant();
                    if (pn.Contains("singleton") || pn.Contains("manager")) { managerish = true; break; }
                }
                if (managerish) d *= 4f;

                if (d < bestScore) { bestScore = d; best = cand; }
            }
            return best;
        }



        private bool LooksLikeDecor(Transform t)
        {
            if (t == null) return false;
            string n = t.gameObject.name.ToLowerInvariant();
            // “คำใบ้ของเฟอร์นิเจอร์” — เติมคำไทยได้ตามต้องการ
            string[] decor =
            {
                "bed","bookshelf","book","shelf","cabinet","table","chair","sofa","couch",
                "rug","mat","plant","flower","vase","trophy","basket","ตะกร้า","เตียง","ตู้","หนังสือ","พรม","กระถาง"
            };
            for (int i = 0; i < decor.Length; i++)
                if (n.Contains(decor[i])) return true;
            // ถ้ามี Renderer ก็นับว่าโอเค (แต่จะโดนตัวกรอง Player/สัตว์ก่อนหน้าอยู่แล้ว)
            return t.GetComponentInChildren<Renderer>(true) != null;
        }

        private static bool NameLooksGroundLike(Transform t)
        {
            if (t == null) return false;
            string n = t.name.ToLowerInvariant();
            string[] ok = { "floor","ground","terrain","road","path","tile","mat","rug","carpet","พื้น","ทาง","ถนน" };
            for (int i = 0; i < ok.Length; i++) if (n.Contains(ok[i])) return true;
            return false;
        }

        // raycast แบบ "เอาแต่พื้นจริง" (ข้ามเพ็ท/โกสต์/และเฟอร์นิเจอร์)
        private bool RaycastGroundOnly(Vector3 origin, Vector3 dir, float maxDist, out RaycastHit best)
        {
            best = default;

            var hits = Physics.RaycastAll(origin, dir, maxDist, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

            if (hits == null || hits.Length == 0) return false;

            float bestScore = float.PositiveInfinity;

            bool inHouse = IsHouseScene(); // ในบ้านมักมีคอลลิเดอร์ซ้อน—อย่าตัดเข้มเกินไป

            for (int i = 0; i < hits.Length; i++)
            {
                var h  = hits[i];
                var tr = h.collider ? h.collider.transform : h.transform;
                if (tr == null) continue;

                // ข้ามโกสต์/ม็อดเรา
                string nm = tr.name;
                if (!string.IsNullOrEmpty(nm) && nm.StartsWith("Tk_", StringComparison.OrdinalIgnoreCase)) continue;

                // ข้ามสัตว์/เพ็ท
                string low = tr.name.ToLowerInvariant();
                if (low.Contains("pet") || low.Contains("animal") || low.Contains("dog") || low.Contains("cat")) continue;

                // ข้าม "เฟอร์นิเจอร์" / ของตกแต่งทั่วไป
                if (LooksLikeDecor(tr) && !NameLooksGroundLike(tr)) continue;

                // ให้คะแนนแบบนุ่ม: ใกล้สุดมาก่อน แล้วบวกโทษหาก "ไม่เหมือนพื้น"
                float penalty = 0f;

                // ถ้าไม่ใช่ในบ้าน คงเงื่อนไขผิวหันขึ้นค่อนข้างชัน
                if (!inHouse && h.normal.y < 0.5f) continue;
                // ในบ้าน: ถ้า normal ไม่ชันขึ้น ให้โทษเล็กน้อยแทนการตัดทิ้ง
                if (inHouse && h.normal.y < 0.5f) penalty += 2f;

                // ถ้าชื่อไม่น่าใช่พื้น ให้โทษ
                if (!NameLooksGroundLike(tr)) penalty += 1f;

                // คะแนนรวม = ระยะ + โทษ
                float sc = h.distance + penalty;
                if (sc < bestScore) { bestScore = sc; best = h; }

            }

            return bestScore < float.PositiveInfinity;
        }


        // คีย์เวิร์ดที่ "ไม่เอาเป็นราก" (พวกผนัง/พื้น/ห้อง)
        private static readonly string[] _banRootNames = {
            "wall","floor","room","house","building","partition","ground","terrain"
        };

        private static Bounds GetWorldBounds(Transform root)
        {
            var rends = root.GetComponentsInChildren<Renderer>(true);
            if (rends.Length == 0) return new Bounds(root.position, Vector3.one * 0.1f);
            Bounds b = new Bounds(rends[0].bounds.center, Vector3.zero);
            for (int i = 0; i < rends.Length; i++) if (rends[i]) b.Encapsulate(rends[i].bounds);
            return b;
        }

        private Transform PromoteToFurnitureRoot(Transform t)
        {
            if (t == null) return null;
            Transform cur = t;
            Bounds childB = GetWorldBounds(cur);

            for (int i = 0; i < 3 && cur.parent != null; i++)
            {
                var parent = cur.parent;

                // 2.1 ตัดออกตามชื่อ
                string pn = parent.name.ToLowerInvariant();
                bool banned = false;
                for (int k = 0; k < _banRootNames.Length; k++)
                    if (pn.Contains(_banRootNames[k])) { banned = true; break; }
                if (banned) break;

                Bounds parentB = GetWorldBounds(parent);

                // 2.2 ถ้าพ่อใหญ่กว่าเดิม "มาก" (โวลลุ่ม > 4×) ให้หยุด ไม่ไต่ขึ้น
                float vChild  = childB.size.x * childB.size.y * childB.size.z + 1e-5f;
                float vParent = parentB.size.x * parentB.size.y * parentB.size.z + 1e-5f;
                if (vParent > vChild * 4f) break;

                // โอเค ค่อยไต่ขึ้น
                cur    = parent;
                childB = parentB;
            }
            return cur;
        }

        private void CopyRendererAppearance(Renderer src, Renderer dst)
        {
            if (src == null || dst == null) return;
            dst.sharedMaterials = src.sharedMaterials;

            // คัดลอกค่าต่ออินสแตนซ์ (สี/เท็กซ์เจอร์/ตัวแปร shader)
            var mpb = new MaterialPropertyBlock();
            src.GetPropertyBlock(mpb);
            dst.SetPropertyBlock(mpb);

            // คัดลอกการรับแสง/เงา เพื่อให้ดูเหมือนต้นฉบับ
            dst.shadowCastingMode = src.shadowCastingMode;
            dst.receiveShadows   = src.receiveShadows;
            dst.lightProbeUsage  = src.lightProbeUsage;
            dst.reflectionProbeUsage = src.reflectionProbeUsage;
        }

        private void PickTemplateFromReticle()
        {
            Camera cam = GetActiveCamera();
            if (cam == null) return;

            Vector3 center = new Vector3((float)Screen.width * 0.5f, (float)Screen.height * 0.5f, 0f);
            Ray ray = cam.ScreenPointToRay(center);

            // ยิง Ray ทั้งลำแล้ว “เลือกชิ้นตกแต่งชิ้นแรกที่ไม่ใช่ผู้เล่น/สัตว์”
            var hits = Physics.RaycastAll(ray, 1000f);
            if (hits == null || hits.Length == 0) return;

            Transform chosen = null;
            float bestDist = float.NegativeInfinity;

            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                var tr = h.transform != null ? h.transform : (h.collider != null ? h.collider.transform : null);
                if (tr == null) continue;

                // ข้าม ghost/ของจากม็อดเราเอง
                if (tr.name.StartsWith("Tk_", StringComparison.OrdinalIgnoreCase)) continue;

                // กัน Player/NPC/สัตว์ ออกก่อน
                if (LooksLikePlayerOrAnimal(tr)) continue;

                // ต้องมี Renderer อยู่ในต้นไม้ และพยายามให้เป็น “ของตกแต่ง”
                bool hasRenderer = tr.GetComponentInChildren<Renderer>(true) != null;
                if (!hasRenderer) continue;

                // ให้คะแนน: เฟอร์นิเจอร์ได้ +คะแนนพิเศษ
                float score = h.distance + (LooksLikeDecor(tr) ? 0f : 1000f);
                if (score < bestDist) { bestDist = score; chosen = tr; }
            }

            if (chosen != null)
            {
                // ดันขึ้นเป็นรากเฟอร์นิเจอร์ก่อนล็อกเป็น template
                var rootT = PromoteToFurnitureRoot(chosen);
                var go = (rootT != null ? rootT.gameObject : chosen.gameObject);

                var has = go.GetComponentsInChildren<Renderer>(true);
                if (has != null && has.Length > 0)
                {
                    _basketTemplate = go;
                    Plugin.L.LogInfo("[Pick] Template: " + _basketTemplate.name + " | renderers=" + has.Length);
                }
            }
            else
            {
                Plugin.L.LogInfo("[Pick] nothing suitable under reticle");
            }
        }


        private int VisibleLayerFor(Camera cam, int preferredLayer)
        {
            if (cam != null && ((cam.cullingMask & (1 << preferredLayer)) != 0))
                return preferredLayer;
            return ChooseBestRenderLayer(cam);
        }

        // ใส่/ถอด debug marker สีม่วงเล็กๆ บนทุกชิ้น
        private void ToggleDebugMarkers()
        {
            _debugMarkers = !_debugMarkers;
            for (int i = 0; i < _spawned.Count; i++)
                if (_spawned[i]) SetDebugMarker(_spawned[i], _debugMarkers);
            if (_ghost) SetDebugMarker(_ghost, _debugMarkers);
            Plugin.L.LogInfo("[Debug] Markers " + (_debugMarkers ? "ON" : "OFF"));
        }

        private void SetDebugMarker(GameObject parent, bool on)
        {
            if (parent == null) return;
            var t = parent.transform.Find("Tk_DebugMarker");
            if (on)
            {
                if (t == null)
                {
                    var m = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    m.name = "Tk_DebugMarker";
                    m.transform.SetParent(parent.transform, false);
                    m.transform.localPosition = Vector3.zero;
                    m.transform.localScale = new Vector3(0.25f, 0.25f, 0.25f);
                    var r = m.GetComponent<Renderer>();
                    if (r != null)
                    {
                        var mat = new Material(r.sharedMaterial);
                        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.magenta);
                        else if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.magenta);
                        r.material = mat;
                    }
                    var c = m.GetComponent<Collider>(); if (c) c.enabled = false;
                    SetLayerRecursively(m, _renderLayer);
                }
            }
            else
            {
                if (t != null) GameObject.Destroy(t.gameObject);
            }
        }

        // รีบังคับเลเยอร์ของทุกชิ้นให้ตรงกับกล้องตอนนี้
        private void ForceRelayerAll()
        {
            Camera camNow = GetActiveCamera();
            int layerToUse = VisibleLayerFor(camNow, _renderLayer);
            _renderLayer = layerToUse; // <<< อัปเดตค่าใช้งานจริงในตัวแปรสถานะ

            for (int i = 0; i < _spawned.Count; i++)
                if (_spawned[i]) SetLayerRecursively(_spawned[i], layerToUse);
            if (_ghost) SetLayerRecursively(_ghost, layerToUse);

            Plugin.L.LogInfo("[LayerFix] applied layer=" + layerToUse + " cam=" + (camNow ? camNow.name : "-"));
        }


        // === Player helpers ===

        // ยิงเรย์จากกึ่งกลางจอ หา "ผู้เล่น" โดยตัดเพ็ท/สัตว์ออก
        private Transform TryRaycastHumanoidFromCenter()
        {
            Camera cam = GetActiveCamera();
            if (cam == null) return null;

            Vector3 origin = cam.transform.position;
            Vector3 dir    = cam.transform.forward;
            var hits = Physics.RaycastAll(origin, dir, 20f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

            int best = -1; float bestDist = float.PositiveInfinity;
            for (int i = 0; i < hits.Length; i++)
            {
                var h  = hits[i];
                var tr = h.collider ? h.collider.transform : h.transform;
                if (tr == null) continue;

                // ต้องมี SkinnedMesh (เป็นตัวละคร/มนุษย์)
                if (tr.GetComponentInParent<SkinnedMeshRenderer>() == null) continue;

                // ตัดของต้องห้ามในสายพ่อแม่ (ประตู/ผู้จัดการ/ซิงเกิลตัน)
                if (NameLooksBannedDeep(tr, 6)) continue;

                // ตัด "เพ็ท/สัตว์" ออกไปเลย
                if (LooksLikePetOrAnimal(tr)) continue;

                if (h.distance < bestDist) { bestDist = h.distance; best = i; }
            }

            if (best >= 0)
            {
                var tr = hits[best].collider ? hits[best].collider.transform : hits[best].transform;
                var anim = tr.GetComponentInParent<Animator>();
                return anim ? anim.transform : tr;
            }
            return null;
        }


        // เลือกโหนดที่ขยับจริงใต้ผู้เล่น (เช่น Hips/Pelvis/Root หรือโหนดของ SkinnedMeshRenderer)
        private Transform GuessPlayerAnchor(Transform playerRoot)
        {
            if (playerRoot == null) return null;

            // 1) หาโหนดตามชื่อที่บ่งชี้ว่าขยับตามตัว
            var t = FindChildByNameAny(playerRoot, PlayerAnchorHints);
            if (t != null) return t;

            // 2) เลือกโหนดของ SkinnedMeshRenderer ที่ใกล้ root สุด (เคลื่อนกับอนิเมชันแน่นอน)
            var smrs = playerRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (smrs != null && smrs.Length > 0) return smrs[0].transform;

            // 3) ถ้าไม่มีจริง ๆ ใช้ playerRoot ไปก่อน
            return playerRoot;
        }

        // คืนค่าตำแหน่ง/ทิศของตัวละครที่ "ขยับจริง" (อิง Animator ถ้ามี)
        private bool GetPlayerPose(Transform player, out Vector3 pos, out Vector3 fwd)
        {
            pos = Vector3.zero; fwd = Vector3.forward;
            if (player == null) return false;

            // lock anchor ใต้ Animator (ขยับจริง)
            if (_playerAnchor == null || _playerAnchor.root != player.root)
                _playerAnchor = GuessPlayerAnchor(player);

            Transform src = _playerAnchor != null ? _playerAnchor : player;

            // ตำแหน่งผู้เล่นจริง
            pos = src.position;

            // คาดเดาทิศหน้า:
            // 1) ถ้ามีการเคลื่อนที่ ให้ใช้เวกเตอร์การเคลื่อนที่เป็นทิศหน้า
            Vector3 vel = pos - _prevPlayerPos;
            _prevPlayerPos = pos;

            Vector3 dir = vel;
            dir.y = 0f;

            // 2) ถ้าไม่ขยับ ให้ลองใช้การหันของโหนดที่เลือก
            if (dir.sqrMagnitude < 1e-5f)
            {
                dir = src.forward; dir.y = 0f;
            }

            // 3) ถ้ายังไม่ดี (เช่น โหนดไม่หมุนจริง) fallback เป็นทิศของกล้อง
            if (dir.sqrMagnitude < 1e-5f)
            {
                var cam = GetActiveCamera();
                if (cam != null) { dir = cam.transform.forward; dir.y = 0f; }
            }

            if (dir.sqrMagnitude < 1e-5f) dir = Vector3.forward;

            // ทำให้นิ่งนิด ๆ กันกระตุก
            dir.Normalize();
            _smoothedFwd = Vector3.Slerp((_smoothedFwd.sqrMagnitude < 1e-5f ? dir : _smoothedFwd), dir, 0.25f);

            fwd = _smoothedFwd.normalized;
            return true;
        }


        private Transform FindPlayer()
        {
            // 0) ใช้ cache ถ้ายัง valid (และไม่ใช่เพ็ท)
            if (_cachedPlayer != null && _cachedPlayer)
            {
                if (!NameLooksBannedDeep(_cachedPlayer, 6) &&
                    _cachedPlayer.GetComponentInChildren<SkinnedMeshRenderer>(true) != null &&
                    !LooksLikePetOrAnimal(_cachedPlayer))
                    return _cachedPlayer;
                _cachedPlayer = null;
            }

            // 1) tag "Player" มาก่อน (น่าเชื่อถือสุด)
            try
            {
                var tagged = GameObject.FindGameObjectWithTag("Player");
                if (tagged != null && tagged.transform &&
                    tagged.transform.GetComponentInChildren<SkinnedMeshRenderer>(true) != null &&
                    !NameLooksBannedDeep(tagged.transform, 6) &&
                    !LooksLikePetOrAnimal(tagged.transform))
                    return _cachedPlayer = tagged.transform;
            } catch {}

            // 2) ชื่อที่พบบ่อย (CharaPlayer/Player/Hero/MC/PC)
            string[] names = { "CharaPlayer","Player","MainCharacter","Hero","MC","PC" };
            var roots = SceneManager.GetActiveScene().GetRootGameObjects();
            for (int r = 0; r < roots.Length; r++)
            {
                var t = FindChildByNameAny(roots[r].transform, names);
                if (t != null &&
                    t.GetComponentInChildren<SkinnedMeshRenderer>(true) != null &&
                    !NameLooksBannedDeep(t, 6) &&
                    !LooksLikePetOrAnimal(t))
                    return _cachedPlayer = t;
            }

            // 3) ยิงเรย์จากกึ่งกลางจอ (ตัดเพ็ทออกในตัว)
            var rayHit = TryRaycastHumanoidFromCenter();
            if (rayHit != null) return _cachedPlayer = rayHit;

            // 4) เฮียริสติกเดิม (ใกล้กึ่งกลางจอ) — ตัดเพ็ทอีกชั้น
            var best = FindLikelyHumanoidNearScreenCenter();
            if (best != null && !LooksLikePetOrAnimal(best))
                return _cachedPlayer = best;

            return null;
        }


        [HideFromIl2Cpp]
        private Transform FindChildByNameAny(Transform root, string[] needles)
        {
            var q = new Queue<Transform>(); q.Enqueue(root);
            while (q.Count > 0)
            {
                var t = q.Dequeue();
                for (int i = 0; i < needles.Length; i++)
                    if (t.name.IndexOf(needles[i], StringComparison.OrdinalIgnoreCase) >= 0)
                        return t;
                for (int i = 0; i < t.childCount; i++) q.Enqueue(t.GetChild(i));
            }
            return null;
        }
        private bool RaycastFloor(Vector3 origin, Vector3 dir, float maxDist, out RaycastHit hit)
        {
            return Physics.Raycast(origin, dir, out hit, maxDist);
        }

        // เลือกผล raycast ชิ้นแรกที่ "ไม่ใช่" เพ็ท/สัตว์/ghost ของเรา
        private bool RaycastNonPet(Vector3 origin, Vector3 dir, float maxDist, int mask, out RaycastHit best)
        {
            best = default(RaycastHit);

            RaycastHit[] hits = Physics.RaycastAll(origin, dir, maxDist, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

            if (hits == null || hits.Length == 0) return false;

            float bestScore = float.PositiveInfinity;
            for (int i = 0; i < hits.Length; i++)
            {
                var h  = hits[i];
                var tr = h.collider ? h.collider.transform : h.transform;
                if (tr == null) continue;

                // ข้าม ghost/ของจากม็อด
                string nm = tr.name;
                if (!string.IsNullOrEmpty(nm) && nm.StartsWith("Tk_", StringComparison.OrdinalIgnoreCase)) continue;

                // ข้ามสัตว์/เพ็ท
                string n = tr.name.ToLowerInvariant();
                if (n.Contains("pet") || n.Contains("animal") || n.Contains("dog") || n.Contains("cat")) continue;

                // ผ่อนเงื่อนไข normal ในบ้านเหมือนกัน
                bool inHouse = IsHouseScene();
                if (!inHouse && Mathf.Abs(h.normal.y) < 0.5f) continue;
                float penalty = (!inHouse && Mathf.Abs(h.normal.y) < 0.5f) ? 999f : 0f;

                float sc = h.distance + penalty;
                if (sc < bestScore) { bestScore = sc; best = h; }

            }
                return bestScore < float.PositiveInfinity;
        }

        // ช่วยหา floor/ceiling ที่ตำแหน่ง XZ เดียวกันเสมอ (แม้ desiredY จะล้นสูง/ต่ำมาก)
        // - ยิงไกลลง/ขึ้น 100 หน่วย แล้วค่อย clamp ด้วย HEIGHT_MARGIN
        private void GetVerticalBoundsAtXZ(Vector3 baseXZ_withY, out float floorY, out float ceilY)
        {
            int mask = Physics.DefaultRaycastLayers;

            floorY = baseXZ_withY.y - 2f;
            ceilY  = baseXZ_withY.y + 3f;

            RaycastHit h;

            // ค้นหาใกล้ระดับเป้าหมายมากขึ้น เพื่อตัดชั้นล่าง
            if (RaycastGroundOnly(new Vector3(baseXZ_withY.x, baseXZ_withY.y + 0.5f, baseXZ_withY.z),
                                Vector3.down, 2.0f, out h))
                floorY = h.point.y + HEIGHT_MARGIN;

            if (RaycastNonPet(new Vector3(baseXZ_withY.x, baseXZ_withY.y - 0.25f, baseXZ_withY.z),
                            Vector3.up, 2.0f, mask, out h))
                ceilY = h.point.y - HEIGHT_MARGIN;

            if (ceilY <= floorY) ceilY = floorY + 0.05f;
        }

        private void DumpAreaSignature()
        {
            try
            {
                var scn = ActiveSceneName();
                var p   = FindPlayer();

                // ถ้ายังไม่มี player (เช่นอยู่หน้าเมนู / ยังโหลดอยู่)
                // อย่าทำ OverlapSphere หนัก ๆ เลย
                if (p == null)
                {
                    Plugin.L.LogInfo("[AreaSig] Scene=" + scn + " (no player yet)");
                    Plugin.L.LogInfo("[AreaSig] Allowed=" + false);
                    return;
                }

                Vector3 pivot = p.position;
                Plugin.L.LogInfo("[AreaSig] Scene=" + scn + " at " + pivot.ToString("F2"));

                // รัศมีเล็กลงหน่อย
                float radius = 12f;
                var cols = Physics.OverlapSphere(
                    pivot,
                    radius,
                    Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Collide
                );

                var bag = new Dictionary<string,int>();
                for (int i = 0; i < cols.Length; i++)
                {
                    var tr = cols[i] ? cols[i].transform : null;
                    for (int up = 0; tr != null && up < 4; up++, tr = tr.parent)
                    {
                        var mbs = tr.GetComponents<MonoBehaviour>();
                        for (int k = 0; k < mbs.Count; k++)
                        {
                            string tn = TypeNameOf(mbs[k]);
                            if (string.IsNullOrEmpty(tn)) continue;
                            if (tn.IndexOf("Tk_", StringComparison.OrdinalIgnoreCase) >= 0) continue; // ข้ามของม็อดเราเอง
                            if (!bag.ContainsKey(tn)) bag[tn] = 0;
                            bag[tn]++;
                        }
                    }
                }

                // log top N
                int printed = 0;
                foreach (var kv in bag.OrderByDescending(kv => kv.Value))
                {
                    Plugin.L.LogInfo("[AreaSig] " + kv.Key + " x" + kv.Value);
                    if (++printed >= 40) break;
                }

                Plugin.L.LogInfo("[AreaSig] Allowed=" + IsAllowedArea(p));
            }
            catch (Exception ex)
            {
                try { Plugin.L.LogError("[AreaSig] fail " + ex); } catch {}
            }
        }




        private void InspectHighlightSpot()
        {
            if (!_placing || _ghost == null) { Plugin.L.LogInfo("[Probe] not in place mode"); return; }

            Vector3 pivot = _ghost.transform.position;
            float   rad   = 0.45f;

            Plugin.L.LogInfo("[Probe] at " + pivot.ToString("F3"));
            Plugin.L.LogInfo("[Probe] Scene=" + ActiveSceneName() + " Allowed=" + IsAllowedArea(FindPlayer()));

            // ยิงลง/ขึ้นตรวจพื้นกับเพดานบริเวณนี้
            float fy, cy; GetVerticalBoundsAtXZ(new Vector3(pivot.x, pivot.y, pivot.z), out fy, out cy);
            Plugin.L.LogInfo("[Probe] floorY=" + fy.ToString("F3") + " ceilY=" + cy.ToString("F3"));

            // เก็บคอมโพเนนท์รอบ ๆ จุด pivot
            var cols = Physics.OverlapSphere(pivot, rad, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Collide);
            int idx = 0;
            for (int i = 0; i < cols.Length; i++)
            {
                var tr = cols[i]?.transform;
                if (tr == null) continue;
                if (tr.name.StartsWith("Tk_", StringComparison.OrdinalIgnoreCase)) continue; // ข้ามของเราเอง

                // chain: t -> parent -> grand
                List<Transform> chain = new List<Transform>();
                for (Transform c = tr; c != null && chain.Count < 4; c = c.parent) chain.Add(c);

                // พิมพ์ chain
                StringBuilder sb = new StringBuilder();
                for (int c = 0; c < chain.Count; c++)
                {
                    if (c > 0) sb.Append(" <- ");
                    sb.Append(chain[c].name);
                }
                Plugin.L.LogInfo("[Probe#" + (++idx) + "] chain: " + sb.ToString());

                // รายชื่อคอมโพเนนท์ (MonoBehaviour) พร้อมชนิดเต็ม
                var mbs = tr.GetComponentsInParent<MonoBehaviour>(true);
                for (int m = 0; m < mbs.Count; m++)
                {
                    string tn = TypeNameOf(mbs[m]);
                    if (string.IsNullOrEmpty(tn)) continue;
                    Plugin.L.LogInfo("[Probe#" + idx + "] type: " + tn);
                }
            }
        }


        // ---- Global debug hotkeys (early catcher) ----
        private float _lastDbgKeyTime = -999f;
        private bool ShouldFireDbg() {
            if (Time.unscaledTime - _lastDbgKeyTime < 0.12f) return false;
            _lastDbgKeyTime = Time.unscaledTime; 
            return true;
        }
        private void HandleGlobalDebugHotkeys_Early()
        {
            // I / F9 : dump snapshot to log
            if (Input.GetKeyDown(KeyCode.I) || Input.GetKeyDown(KeyCode.F9))
            {
                if (ShouldFireDbg())
                {
                    try { DumpDebugToLog(); ShowToast("Debug dumped to log.", Color.yellow, 2f); } catch {}
                }
            }

            // G / F10 : font diagnostics
            if (Input.GetKeyDown(KeyCode.G) || Input.GetKeyDown(KeyCode.F10))
            {
                if (ShouldFireDbg())
                {
                    try { FontBundle.DumpFontDiagnostics(); ShowToast("Font diagnostics dumped.", Color.yellow, 2f); } catch {}
                }
            }

            // K / F11 : area/spot probe
            if (Input.GetKeyDown(KeyCode.K) || Input.GetKeyDown(KeyCode.F11))
            {
                if (ShouldFireDbg())
                {
                    try
                    {
                        if (_placing) InspectHighlightSpot();
                        else          DumpAreaSignature();
                        ShowToast("Probe logged.", Color.yellow, 2f);
                    } catch {}
                }
            }
        }



        // -------- main loop --------
        void Update()
        {
            // ALWAYS catch debug keys first (works even during scene/menu)
            HandleGlobalDebugHotkeys_Early();
            // detect scene change

            // ---- FONT DEBUG HOTKEYS ----
            // 1:     log bundle basics (path/size/SHA1)
            // 2:    list all assets in bundle + attempt untyped load
            // 3:    probe TMP runtime (defaults, counts)
            // 4:    spawn proof label using bundle font
            // ---- FONT DEBUG HOTKEYS (1,2,3,4 / Keypad 1,2,3,4) ----
            if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1))
                GBZLLEMods.FontBundle.Debug_LogBundleBasics();

            if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2))
                GBZLLEMods.FontBundle.Debug_ListAllAssetsInBundle();

            if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3))
                GBZLLEMods.FontBundle.Debug_ProbeTMPRuntime();

            if (Input.GetKeyDown(KeyCode.Alpha4) || Input.GetKeyDown(KeyCode.Keypad4))
                GBZLLEMods.FontBundle.Debug_SpawnProofLabel();



            string _nowScene = ActiveSceneName();
            if (!string.Equals(_nowScene, _sceneNameCache, StringComparison.Ordinal))
            {
                Plugin.L.LogInfo("[SceneChanged] " + (_sceneNameCache ?? "-") + " -> " + _nowScene);

                // reset mod state on scene switch
                _placing = false;
                DestroyGhost();
                _basketTemplate = null;
                _loaded = false;
                _sceneNameCache = _nowScene;

                // ห้ามเรียก DumpAreaSignature() ที่นี่ (ตอนนี้อาจยังไม่มี player)
                // เราจะ debug ด้วยปุ่ม K ภายหลังแทน

                // ยังไม่แน่ใจว่าฉากนี้มี player หรือยัง → หยุดทำงานเมธอดนี้ในเฟรมแรกก่อน
                return;
            }

            // ===== ป้องกันค้าง: ถ้าเรายังไม่เข้าสู่ gameplay (ยังไม่มี player spawn) =====
            if (!_inGameplay)
            {
                // throttle การหา player: เช็คแค่ทุก ๆ 0.5 วิ
                if (Time.time < _nextPlayerProbeTime)
                    return;
                _nextPlayerProbeTime = Time.time + 0.5f;

                var probePlayer = FindPlayer();
                if (probePlayer == null)
                {
                    // ยังอยู่หน้าเมนู / โหลด / คัตซีน → ปิดโหมดวาง และอย่าสร้าง ghost
                    _placing = false;
                    DestroyGhost();
                    return;
                }

                // ตอนนี้เราเชื่อว่าเข้าสู่ gameplay แล้ว
                _inGameplay = true;
            }

            // โหลดของบ้านครั้งแรกในฉากบ้านเท่านั้น (จะไม่รันบนเมนู/เมืองอีกแล้วเพราะ IsHouseScene() แก้แล้ว)
            if (!_loaded && IsHouseScene()) { LoadPlaced(); _loaded = true; }

            // สร้าง/อัปเดต toast UI
            try { EnsureToastCanvas(); SyncToastCanvas(); } catch {}

            // ==== HOTKEYS (global) ====


            // ==== HOTKEYS (global) ====
            if (Input.GetKeyDown(KeyCode.P))
            {
                // ถ้าจะ "เปิด" โหมด ต้องตรวจพื้นที่ก่อน (House/Farm เท่านั้น)
                if (!_placing)
                {
                    Transform pNowChk = FindPlayer();
                    if (!IsAllowedArea(pNowChk))
                    {
                        ShowToast("Cannot enter place mode in this area.", Color.red, 2f);
                        FlashGhostRed(1.0f);
                        return; // Reject: คงสถานะเป็น OFF
                    }
                }

                _placing = !_placing;
                Plugin.L.LogInfo(_placing ? "[PlaceMode] ON" : "[PlaceMode] OFF");

                _hasStablePos = false;
                _ghostYOffset = 0f; // reset vertical offset ทุกครั้งที่เข้าโหมด
                _yaw = 0f;

                if (_placing)
                {
                    if (_ghost == null) _ghost = CreateBlueTileGhost();
                    ForceRelayerAll();

                    RemoveAllPlacedCubes();

                    var pNow = FindPlayer();
                    Plugin.L.LogInfo("[PlayerDetect] using=" + (pNow ? pNow.name : "null"));

                    _cachedPlayer = pNow;
                    _playerAnchor = null;

                    // พยายามล็อก default template ตั้งแต่ต้น
                    if (_basketTemplate == null) TryResolveBasketTemplate();
                }
                else { DestroyGhost(); return; }
            }


            if (Input.GetKeyDown(KeyCode.L)) {
                _forceAllowEverywhere = !_forceAllowEverywhere;
                Plugin.L.LogInfo("[SceneGuard] " + (_forceAllowEverywhere ? "FORCED" : "HOUSE-ONLY") + " | ActiveScene=" + ActiveSceneName());
                if (_placing && _ghost == null) _ghost = CreateBlueTileGhost();
                ForceRelayerAll();
            }
            if (Input.GetKeyDown(KeyCode.H))
            {
                _hudVisible = !_hudVisible;
                try
                {
                    EnsureToastCanvas();
                    SyncToastCanvas();
                }
                catch (System.Exception ex)
                {
                    Log($"[DebugHotkey/H] Ensure/Sync failed: {ex.Message}");
                }
            }

            // == DEBUG: กด I เพื่อดัมพ์สถานะลงไฟล์ ==
            if (Input.GetKeyDown(KeyCode.I))
            {
                try
                {
                    DumpDebugToLog();
                    ShowToast("Dumped debug to log (1–4, G)", Color.white);
                }
                catch (System.Exception ex)
                {
                    Log($"[DebugHotkey/I] exception: {ex.Message}");
                }
            }


            // Dump font state
            if (Input.GetKeyDown(KeyCode.G))
            {
                FontBundle.DumpFontDiagnostics();
                Plugin.L.LogInfo("[FontDiag] pressed G");
            }


            if (Input.GetKeyDown(KeyCode.U)) ForceRelayerAll();
            if (Input.GetKeyDown(KeyCode.K))
            {
                bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                if (shiftHeld)
                {
                    ToggleDebugMarkers();
                }
                else
                {
                    if (_placing)
                    {
                        // โหมดวางของอยู่แล้ว -> ตรวจจุด ghost
                        InspectHighlightSpot();
                    }
                    else
                    {
                        // อยู่นอกโหมด -> ขอข้อมูล scene/area/Allowed ตอนนี้
                        DumpAreaSignature();
                    }
                }
            }

            if (Input.GetKeyDown(KeyCode.O)) PickTemplateFromReticle();
            if (Input.GetKeyDown(KeyCode.T)) { _placeAsTrigger = !_placeAsTrigger; Plugin.L.LogInfo("[PlaceMode] Trigger=" + _placeAsTrigger); }
            if (Input.GetKeyDown(KeyCode.Y)) { _makeStatic = !_makeStatic; Plugin.L.LogInfo("[PlaceMode] Static=" + _makeStatic); }
            if (Input.GetKeyDown(KeyCode.F7))
            {
                try
                {
                    TryTeardownToastCanvas();
                    _toastText = null;
                    _toastGo   = null;
                }
                catch (System.Exception ex)
                {
                    Log($"[DebugHotkey/F7] Teardown failed: {ex.Message}");
                }
            }
            if (Input.GetKeyDown(KeyCode.X)) RemoveAllPlacedObjects();
            if (Input.GetKeyDown(KeyCode.F8)) { RemoveAllPlacedObjects(); DestroyGhost(); }

            if (!_placing) { if (_ghost) DestroyGhost(); return; }

            // ==== Placement preview (ghost) ====
            // --- Block game LMB/RMB while placing (เรายังอ่านสำเนาของเราก่อนรีเซ็ต) ---
            bool _lmbDown = Input.GetMouseButtonDown(0);
            bool _rmbDown = Input.GetMouseButtonDown(1);
            bool _lmbHeld = Input.GetMouseButton(0);
            bool _rmbHeld = Input.GetMouseButton(1);
            bool _enterDown = Input.GetKeyDown(KeyCode.Return);
            bool _spaceDown = Input.GetKeyDown(KeyCode.Space);

            Camera cam = GetActiveCamera();
            if (cam == null) return;
            _lastCamName = cam.name;

            _renderLayer = VisibleLayerFor(cam, _basketTemplate != null ? _basketTemplate.layer : ChooseBestRenderLayer(cam));
            if (_ghost == null) _ghost = CreateBlueTileGhost();
            if (_ghost.layer != _renderLayer) SetLayerRecursively(_ghost, _renderLayer);

            // --- Handle Q/E rotation and Z/C height adjust ---
            bool usedQE = false;
            bool usedZC = false;

            // หมุนซ้าย/ขวา
            if (Input.GetKey(KeyCode.Q))
            {
                _yaw -= ROTATE_SPEED_DEG * Time.deltaTime;
                usedQE = true;
            }
            if (Input.GetKey(KeyCode.E))
            {
                _yaw += ROTATE_SPEED_DEG * Time.deltaTime;
                usedQE = true;
            }

            

            // อย่าแก้ _ghostYOffset ตรงนี้
            // (เราจะอัปเดต _ghostYOffset จาก Z/C ด้านล่าง ตอนคำนวณ ghost จริง ๆ)




            // คำนวณตำแหน่งฐานจากหน้าผู้เล่น (หรือกล้อง)
            Vector3 basePos; Quaternion baseRot;
            Transform player = FindPlayer();
            if (!TryGetFrontPlacement(player, out basePos, out baseRot))
            {
                if (!TryGetPlacementFromCamera(cam, out basePos))
                    basePos = cam.transform.position + cam.transform.forward * 2.0f;
                baseRot = Quaternion.Euler(0f, _yaw, 0f);
            }

            // -------------------------------------------------
            // อัปเดตตำแหน่ง/ความสูง/การหมุนของ ghost
            // -------------------------------------------------
            {
                // 0) เช็คว่าอนุญาตให้วางตรงฉากนี้ไหม (บ้าน / ฟาร์ม เท่านั้น)
                Transform playerNow = FindPlayer();
                bool allowed = IsAllowedArea(playerNow);
                bool inHouse = IsHouseScene();

                if (!allowed)
                {
                    // ถ้าห้ามวาง (เช่น เมือง) ก็ซ่อนไว้ แล้วจบ
                    if (_ghost && _ghost.activeSelf)
                        _ghost.SetActive(false);
                    return;
                }
                else
                {
                    if (_ghost && !_ghost.activeSelf)
                        _ghost.SetActive(true);
                }

                // 1) หาตำแหน่ง "หน้า 1 ช่อง" ของตัวละคร (ตำแหน่ง ghost ควรไปโผล่ตรงนี้ในแกน XZ)
                Vector3 frontPos;
                Quaternion frontRot;
                if (!TryGetFrontPlacement(playerNow, out frontPos, out frontRot))
                {
                    // fallback ถ้าหาไม่ได้จริงๆ
                    frontPos = _hasStablePos ? _lastStablePos : playerNow.position;
                    frontRot = Quaternion.Euler(0f, _lastYawForStable + _yaw, 0f);
                }

                // frontXZ = จุด XZ ข้างหน้าตัวละคร 1 ช่อง (เราจะใช้ XZ นี้เสมอ)
                Vector3 frontXZ = new Vector3(frontPos.x, 0f, frontPos.z);

                // 2) เอาความสูง "ระดับพื้น ณ เท้าผู้เล่นจริง"
                //    -> ตรงนี้เรียก TryGetFootGroundSnap() ที่เราเพิ่งแพตช์ด้านบน
                Vector3 footXZ;
                float   footFloorY;
                float   yawBaseDeg;
                if (!TryGetFootGroundSnap(playerNow, out footXZ, out footFloorY, out yawBaseDeg))
                {
                    // ถ้า snap ไม่ได้จริง ๆ fallback เป็น frontPos เดิม
                    footFloorY = frontPos.y;
                    yawBaseDeg = _lastYawForStable;
                }
                _lastYawForStable = yawBaseDeg;

                // ศูนย์กลาง ghost เมื่อ "วางบนพื้น" = พื้น + ครึ่งความสูง cube + margin
                float baseGroundY = footFloorY + GHOST_HALF_H + HEIGHT_MARGIN;

                // 3) อ่านปุ่ม Z/C ตอนนี้เลย (Z=ลง, C=ขึ้น)
                bool zmoved = false;
                if (Input.GetKey(KeyCode.Z))
                {
                    // ลดความสูงลง -> ใกล้พื้น
                    _ghostYOffset -= YADJUST_SPEED * Time.deltaTime;
                    zmoved = true;
                }
                if (Input.GetKey(KeyCode.C))
                {
                    // ยกสูงขึ้น
                    _ghostYOffset += YADJUST_SPEED * Time.deltaTime;
                    zmoved = true;
                }
                if (zmoved) usedZC = true; // บอกว่าเราใช้อินพุต Z/C แล้ว

                // 4) จำกัดความสูงตามกติกา
                //    - 0 = ติดพื้น (อย่าจมต่ำกว่านี้)
                //    - maxUp = 1.5x ส่วนสูงตัวละคร (ยกได้สูงสุดแค่นั้น)
                float playerHeightGuess = EstimatePlayerHeight(playerNow); // มีในคลาสแล้ว
                if (playerHeightGuess < 0.5f) playerHeightGuess = 1.6f;    // กันหลุดค่าเพี้ยน

                float maxUp = playerHeightGuess * 1.5f;

                // clamp _ghostYOffset ให้อยู่ในช่วง [0 , maxUp]
                if (_ghostYOffset < 0f)      _ghostYOffset = 0f;
                if (_ghostYOffset > maxUp)   _ghostYOffset = maxUp;


                // 5) ตำแหน่งสุดท้ายของ ghost
                Vector3 finalPos = new Vector3(
                    frontXZ.x,
                    baseGroundY + _ghostYOffset,
                    frontXZ.z
                );

                // หมุนตามทิศหน้า (yawBaseDeg) + หมุนเพิ่มจาก Q/E (_yaw)
                float finalYawDeg = yawBaseDeg + _yaw;
                Quaternion finalRot = Quaternion.Euler(0f, finalYawDeg, 0f);

                // apply ไปที่ ghost จริง
                _ghost.transform.position = finalPos;
                _ghost.transform.rotation = finalRot;
            }
            // -------------------------------------------------

            // อัปเดตสี ghost (ฟ้า=ok / แดง=error)
            UpdateGhostTint();

            // ถ้าเราใช้ Q/E หรือ Z/C หรือคลิกเมาส์ในโหมดวาง ให้กินอินพุตหลักของเกม
            bool usedMouse = _lmbDown || _rmbDown || _lmbHeld || _rmbHeld;
            if (_consumeQEInputs && (usedQE || usedZC || usedMouse))
            {
                try { Input.ResetInputAxes(); } catch {}
            }

            // --- จบส่วนอัปเดตตำแหน่ง ghost ---
                        

            // คลิกซ้าย/Enter/Space: วาง
            if (_lmbDown || _enterDown || _spaceDown)
            {
                Transform playerNow = FindPlayer();
                bool allowed = IsAllowedArea(playerNow);
                if (!allowed)
                {
                    FlashGhostRed(1.0f);
                    ShowToast("Cannot place here", Color.red, 2f);
                    try { Input.ResetInputAxes(); } catch {}
                    return;
                }
                // ที่เหลือเหมือนเดิม (ในบ้านวางจริงและออกโหมด)
                var t = (_ghost != null) ? _ghost.transform : null;

                // พารามิเตอร์ตัวที่สามของ PlaceSolid() คือ "saveNow"
                // เราบังคับ true ไปเลยเพื่อให้มันเซฟ + ยิง toast ด้านใน
                if (t != null) PlaceSolid(t.position, t.rotation, true);

                _placing = false;
                DestroyGhost();

                // ยิง toast ซ้ำตรงนี้ก็ยังได้ ไม่เป็นไร จะช่วยยืนยันว่าฟังก์ชันรันจริง
                ShowToast("Placed successfully", Color.yellow, 2f);

                try { Input.ResetInputAxes(); } catch {}
                return;

            }
        }



        private void RemoveAllPlacedObjects()
        {
            int removed = 0;
            for (int i = _spawned.Count - 1; i >= 0; i--)
            {
                var go = _spawned[i];
                if (go != null) GameObject.Destroy(go);
                _spawned.RemoveAt(i);
                removed++;
            }
            Plugin.L.LogInfo("[Cleanup] Removed ALL placed objects: " + removed);
            SavePlaced();
        }

        void Start()
        {
            // สร้าง Toast Canvas ตั้งแต่ต้นเกม แล้วทำให้มันอยู่ข้ามฉากได้
            EnsureToastCanvas();
            if (_toastGO) DontDestroyOnLoad(_toastGO);
        }


        // -------- ghost (cyan transparent tile) + tint/toast helpers --------
        private GameObject CreateBlueTileGhost()
        {
            var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
            g.name = "Tk_GhostTile";
            g.layer = _renderLayer;
            g.transform.localScale = new Vector3(0.8f, 0.05f, 0.8f);

            var r = g.GetComponent<Renderer>();
            if (r != null)
            {
                var m = MakeCyanTransparentMaterial();
                if (m != null) r.material = m;
                else
                {
                    var mat = new Material(r.sharedMaterial);
                    Color c = new Color(0f, 0.8f, 1f, 0.35f);
                    if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);
                    else if (mat.HasProperty("_Color")) mat.SetColor("_Color", c);
                    r.material = mat;
                }
                _ghostMat = r.material; // เก็บไว้ปรับสีเร็ว ๆ
            }
            var col = g.GetComponent<Collider>();
            if (col != null) col.enabled = false;
            SetGhostTint(_ghostCyan);
            return g;
        }

        private Material MakeCyanTransparentMaterial()
        {
            Shader sh = Shader.Find("Universal Render Pipeline/Unlit")
                    ?? Shader.Find("Universal Render Pipeline/Simple Lit")
                    ?? Shader.Find("Unlit/Color")
                    ?? Shader.Find("Sprites/Default");
            if (sh == null) return null;

            var m = new Material(sh);
            Color c = new Color(0f, 0.8f, 1f, 0.35f);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            else if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 1f); // Transparent
            if (m.HasProperty("_ZWrite"))  m.SetFloat("_ZWrite", 0f);
            m.renderQueue = 3000;
            return m;
        }

        // --- tint/flash/ toast ---
        private void SetGhostTint(Color c)
        {
            if (_ghostMat != null)
            {
                if (_ghostMat.HasProperty("_BaseColor")) _ghostMat.SetColor("_BaseColor", c);
                else if (_ghostMat.HasProperty("_Color")) _ghostMat.SetColor("_Color", c);
                else _ghostMat.color = c;
                return;
            }
            if (_ghost != null)
            {
                var r = _ghost.GetComponent<Renderer>();
                if (r != null)
                {
                    var mat = r.material;
                    if (mat != null)
                    {
                        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);
                        else if (mat.HasProperty("_Color")) mat.SetColor("_Color", c);
                        else mat.color = c;
                        _ghostMat = mat;
                    }
                }
            }
        }
        private void UpdateGhostTint()
        {
            Color want = (Time.time < _ghostFlashRedUntil) ? _ghostRed : _ghostCyan;
            SetGhostTint(want);
        }
        private void FlashGhostRed(float seconds = 1f) { _ghostFlashRedUntil = Time.time + seconds; }


        // -------- place real object --------
        private void PlaceSolid(Vector3 pos, Quaternion rot, bool saveNow)
        {
            if (_basketTemplate == null) TryResolveBasketTemplate();

            // ใช้ "renderer-copy only" เพื่อกันปัญหาเลเยอร์/สคริปต์ของพรีแฟบเดิม
            var source = EnsureRenderableTemplate(_basketTemplate);
            bool usedInstantiate = false;

            // 1) พยายามก็อปปี้จาก Renderer
            GameObject placed = SpawnCloneFromRenderers(source, pos, rot, "Tk_PlacedBasket");

            // 2) ถ้าไม่ได้ผลและยังมี source → ลอง “Safe Instantiate” แล้ว Strip สคริปต์ออก
            if (placed == null && source != null)
            {
                placed = SafeInstantiateFromTemplate(source, pos, rot);
                usedInstantiate = placed != null;
            }

            // ถ้าก็อปปี้เรนเดอร์ไม่สำเร็จ ค่อยถอยไปเป็นลูกบาศก์ม่วง
            if (placed == null)
            {
                placed = GameObject.CreatePrimitive(PrimitiveType.Cube);
                placed.name = "Tk_PlacedCube";
                placed.transform.position = pos;
                placed.transform.rotation = rot;
                placed.transform.localScale = new Vector3(0.6f, 0.6f, 0.6f);
                var r = placed.GetComponent<Renderer>();
                if (r != null)
                {
                    var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
                    var m  = sh != null ? new Material(sh) : new Material(r.sharedMaterial);
                    if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.magenta);
                    else if (m.HasProperty("_Color")) m.SetColor("_Color", Color.magenta);
                    if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 0f); // Opaque
                    r.material = m;
                }
            }

            // บังคับเลเยอร์ให้ "มองเห็นได้โดยกล้องปัจจุบัน"
            Camera camNow = GetActiveCamera();
            int layerToUse = VisibleLayerFor(camNow, _renderLayer);
            SetLayerRecursively(placed, layerToUse);

            // เปิด renderer ทั้งหมด + กันวัสดุโปร่งใสโดยไม่ตั้งใจ
            var rends = placed.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rends.Length; i++)
            {
                var rr = rends[i];
                rr.enabled = true;
                try
                {
                    // ทำให้อัลฟา = 1 และหลีกเลี่ยงโหมด Transparent
                    var mats = rr.materials;
                    for (int m = 0; m < mats.Length; m++)
                    {
                        var mm = mats[m];
                        if (mm == null) continue;
                        if (mm.HasProperty("_BaseColor"))
                        {
                            var c = mm.GetColor("_BaseColor"); c.a = 1f; mm.SetColor("_BaseColor", c);
                        }
                        else if (mm.HasProperty("_Color"))
                        {
                            var c = mm.GetColor("_Color"); c.a = 1f; mm.SetColor("_Color", c);
                        }
                        if (mm.HasProperty("_Surface")) mm.SetFloat("_Surface", 0f); // Opaque
                    }
                }
                catch { }
            }

            // colliders / physics
            var cols = placed.GetComponentsInChildren<Collider>(true);

            // ถ้ายังไม่มีคอลลิเดอร์เลย → สร้าง BoxCollider รวมตามขนาดเรนเดอร์ทั้งหมด
            if (cols == null || cols.Length == 0)
            {
                AddCombinedBoxCollider(placed);

                // อัปเดตทรานส์ฟอร์ม/คอลลิเดอร์ให้เอนจินรับรู้ (กันเคส IL2CPP/URP บางฉาก)
                try { Physics.SyncTransforms(); } catch { }

                cols = placed.GetComponentsInChildren<Collider>(true);
            }

            // ตั้ง trigger/on-collision ตามโหมดที่เลือก
            for (int i = 0; i < cols.Length; i++)
                cols[i].isTrigger = _placeAsTrigger;

            // ฟิสิกส์/สเตติก
            if (_makeStatic) placed.isStatic = true;
            else
            {
                var rb = placed.GetComponent<Rigidbody>() ?? placed.AddComponent<Rigidbody>();
                rb.isKinematic = false;
                rb.useGravity = true;
                rb.mass = 1f;
            }

            // จัด parent ใต้โฮสต์
            var host = GameObject.Find("Tk_ModHost");
            if (host != null) placed.transform.SetParent(host.transform, true);

            // (no snap: allow floating placement)

            _spawned.Add(placed);
            Plugin.L.LogInfo("[PlaceMode] Placed (" +
                (usedInstantiate ? "instantiate" : (placed.name.Contains("Cube") ? "cube" : "renderer-copy")) +
                ") at " + pos.ToString());

            if (_debugMarkers) SetDebugMarker(placed, true);

            if (saveNow)
            {
                SavePlaced();

                // Toast HUD บนจอ สีเขียว อยู่ประมาณ 2 วิ
                ShowToast("place success", Color.green, 2f);
            }

        }   // <<< ปิด PlaceSolid ที่นี่ ให้เมธอดนี้จบลงจริง ๆ

        // เมธอดระดับคลาส (ไม่ใช่ local function ภายใน PlaceSolid)
        private GameObject SafeInstantiateFromTemplate(GameObject src, Vector3 pos, Quaternion rot)
        {
            try
            {
                var clone = UnityEngine.Object.Instantiate(src, pos, rot);
                clone.name = src.name + "_Placed";

                // ตัดสคริปต์/อนิเมชัน/ฟิสิกส์ออกให้เหลือ “เรนเดอร์ล้วน ๆ”
                var anims = clone.GetComponentsInChildren<Animator>(true);
                for (int i = 0; i < anims.Length; i++) Destroy(anims[i]);

                var rbs = clone.GetComponentsInChildren<Rigidbody>(true);
                for (int i = 0; i < rbs.Length; i++) Destroy(rbs[i]);

                var mbs = clone.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < mbs.Length; i++) Destroy(mbs[i]);

                // ถ้าไม่มี Collider เลย → รวมกรอบแล้วใส่ BoxCollider ให้
                var cols = clone.GetComponentsInChildren<Collider>(true);
                if (cols == null || cols.Length == 0) AddCombinedBoxCollider(clone);

                // ให้เลเยอร์ถูกกล้องเห็น
                Camera camNow = GetActiveCamera();
                int layerToUse = VisibleLayerFor(camNow, _renderLayer);
                SetLayerRecursively(clone, layerToUse);

                return clone;
            }
            catch (Exception ex)
            {
                Plugin.L.LogError("[SafeInstantiate] failed: " + ex);
                return null;
            }
        }
    

        // find template in scene
        private void TryResolveBasketTemplate()
        {
            try
            {
                // 0) ใช้ DEFAULT_TEMPLATE_NAME ก่อน (ถ้าเจอให้ล็อกทันที)
                if (_basketTemplate == null && TryResolveDefaultTemplateFirst())
                {
                    Plugin.L.LogInfo("[Default] Template locked: " + _basketTemplate.name);
                    return;
                }

                // 1) search by basket-like name in the current scene
                var roots = SceneManager.GetActiveScene().GetRootGameObjects();
                for (int r = 0; r < roots.Length; r++)
                {
                    var t = FindChildByNameHints(roots[r].transform);
                    if (t != null)
                    {
                        _basketTemplate = EnsureRenderableTemplate(t.gameObject);
                        Plugin.L.LogInfo("[Basket] Template locked from scene: " + _basketTemplate.name);
                        return;
                    }
                }

                // 2) last chance ray from screen centre
                Camera cam = GetActiveCamera();
                if (cam != null)
                {
                    Ray ray = cam.ScreenPointToRay(new Vector3((float)Screen.width * 0.5f, (float)Screen.height * 0.5f, 0f));
                    RaycastHit hit;
                    if (Physics.Raycast(ray, out hit, 1000f))
                    {
                        GameObject g = hit.collider != null ? hit.collider.gameObject : null;
                        if (g != null && NameLooksLikeBasket(g.name))
                        {
                            _basketTemplate = EnsureRenderableTemplate(g);
                            Plugin.L.LogInfo("[Basket] Template locked from raycast: " + _basketTemplate.name);
                            return;
                        }
                    }
                }

                Plugin.L.LogInfo("[Basket] Not found — will fallback to cube.");
            }
            catch (Exception ex)
            {
                Plugin.L.LogError("[Basket] Resolve failed: " + ex);
            }
        }

        // helper: ค้นหาโหนดชื่อเป๊ะ
        private bool TryResolveDefaultTemplateFirst()
        {
            try
            {
                var scene = SceneManager.GetActiveScene();
                if (!scene.IsValid() || string.IsNullOrEmpty(DEFAULT_TEMPLATE_NAME)) return false;

                var roots = scene.GetRootGameObjects();
                for (int i = 0; i < roots.Length; i++)
                {
                    var found = FindDeepByName(roots[i].transform, DEFAULT_TEMPLATE_NAME);
                    if (found != null)
                    {
                        var go = EnsureRenderableTemplate(found.gameObject);
                        if (go != null)
                        {
                            _basketTemplate = go;
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex) { Plugin.L.LogError("[Default] resolve failed: " + ex); }
            return false;
        }

        private Transform FindDeepByName(Transform root, string want)
        {
            var q = new Queue<Transform>(); q.Enqueue(root);
            while (q.Count > 0)
            {
                var t = q.Dequeue();
                if (t.name.Equals(want, StringComparison.OrdinalIgnoreCase)) return t;
                for (int i = 0; i < t.childCount; i++) q.Enqueue(t.GetChild(i));
            }
            return null;
        }


        private bool NameLooksLikeBasket(string n)
        {
            if (string.IsNullOrEmpty(n)) return false;
            for (int i = 0; i < BasketHints.Length; i++)
                if (n.IndexOf(BasketHints[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
        private Transform FindChildByNameHints(Transform root)
        {
            var q = new Queue<Transform>();
            q.Enqueue(root);
            while (q.Count > 0)
            {
                var t = q.Dequeue();
                if (NameLooksLikeBasket(t.name)) return t;
                for (int i = 0; i < t.childCount; i++) q.Enqueue(t.GetChild(i));
            }
            return null;
        }

        // clone from renderers
        // clone from renderers
        private GameObject SpawnCloneFromRenderers(GameObject template, Vector3 pos, Quaternion rot, string newName)
        {
            try
            {
                if (template == null) return null;

                var root = new GameObject(newName);
                root.transform.position = pos;
                root.transform.rotation = rot;

                int built = 0;

                // MeshRenderer + MeshFilter
                var mrs = template.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < mrs.Length; i++)
                {
                    var srcR = mrs[i];
                    var srcF = srcR.GetComponent<MeshFilter>();
                    if (srcF == null || srcF.sharedMesh == null) continue;

                    var child = new GameObject(srcR.gameObject.name);
                    child.transform.SetParent(root.transform, false);

                    var t = srcR.transform;
                    child.transform.position = pos + (t.position - template.transform.position);
                    child.transform.rotation = rot * (Quaternion.Inverse(template.transform.rotation) * t.rotation);
                    child.transform.localScale = t.lossyScale;
                    child.layer = _renderLayer;

                    var mf = child.AddComponent<MeshFilter>(); mf.sharedMesh = srcF.sharedMesh;
                    var mr = child.AddComponent<MeshRenderer>(); mr.sharedMaterials = srcR.sharedMaterials; mr.enabled = true;
                    built++;
                }

                // SkinnedMeshRenderer → bake to static mesh
                var smrs = template.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                for (int i = 0; i < smrs.Length; i++)
                {
                    var s = smrs[i];
                    if (s.sharedMesh == null) continue;

                    var child = new GameObject(s.gameObject.name + "_Baked");
                    child.transform.SetParent(root.transform, false);

                    var t = s.transform;
                    child.transform.position = pos + (t.position - template.transform.position);
                    child.transform.rotation = rot * (Quaternion.Inverse(template.transform.rotation) * t.rotation);
                    child.transform.localScale = t.lossyScale;
                    child.layer = _renderLayer;

                    var baked = new Mesh();
                    try { s.BakeMesh(baked); } catch {}
                    if (baked.vertexCount == 0) continue;

                    var mf = child.AddComponent<MeshFilter>();    mf.sharedMesh = baked;
                    var mr = child.AddComponent<MeshRenderer>();  mr.sharedMaterials = s.sharedMaterials; mr.enabled = true;
                    built++;
                }

                if (built == 0) { UnityEngine.Object.Destroy(root); return null; }
                SetLayerRecursively(root, _renderLayer);
                return root;
            }
            catch (Exception ex)
            {
                Plugin.L.LogError("[RendererCopy] failed: " + ex);
                return null;
            }
        }


        // utils
        private void DestroyGhost() { if (_ghost != null) { GameObject.Destroy(_ghost); _ghost = null; } }
        private void ResetAll()
        {
            for (int i = 0; i < _spawned.Count; i++) if (_spawned[i] != null) GameObject.Destroy(_spawned[i]);
            _spawned.Clear(); SavePlaced(); Plugin.L.LogInfo("[PlaceMode] Reset all placed objects.");
        }
        private void SetLayerRecursively(GameObject go, int layer)
        {
            if (go == null) return;
            go.layer = layer;
            var t = go.transform;
            for (int i = 0; i < t.childCount; i++) SetLayerRecursively(t.GetChild(i).gameObject, layer);
        }
        private float GuessHalfHeightForPlacement()
        {
            if (_basketTemplate != null)
            {
                float maxY = 0.25f;
                var rends = _basketTemplate.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < rends.Length; i++) maxY = Mathf.Max(maxY, rends[i].bounds.extents.y);
                return maxY;
            }
            return (_ghost != null ? _ghost.transform.localScale.y * 0.5f : 0.3f);
        }

        // รวมเรนเดอร์ทั้งหมดเป็นกรอบเดียว แล้วสร้าง BoxCollider ครอบ (local space ของ root)
        private void AddCombinedBoxCollider(GameObject root)
        {
            if (root == null) return;

            var rends = root.GetComponentsInChildren<Renderer>(true);
            if (rends == null || rends.Length == 0) return;

            // รวม bounds (world space) จาก renderer ทุกตัว
            Bounds wb = new Bounds(rends[0].bounds.center, Vector3.zero);
            for (int i = 0; i < rends.Length; i++)
            {
                var r = rends[i];
                if (r == null) continue;
                wb.Encapsulate(r.bounds);
            }

            // แปลงกรอบโลก → จุดมุม 8 มุม → กลับเป็น local ของ root
            Vector3 c = wb.center, e = wb.extents;
            Vector3[] corners = new Vector3[] {
                c + new Vector3( e.x,  e.y,  e.z), c + new Vector3( e.x,  e.y, -e.z),
                c + new Vector3( e.x, -e.y,  e.z), c + new Vector3( e.x, -e.y, -e.z),
                c + new Vector3(-e.x,  e.y,  e.z), c + new Vector3(-e.x,  e.y, -e.z),
                c + new Vector3(-e.x, -e.y,  e.z), c + new Vector3(-e.x, -e.y, -e.z)
            };

            Vector3 min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (int i = 0; i < 8; i++)
            {
                Vector3 lp = root.transform.InverseTransformPoint(corners[i]);
                min = Vector3.Min(min, lp);
                max = Vector3.Max(max, lp);
            }

            // กันเคสโมเดลแบนมาก → เพิ่มความหนาอย่างน้อยเล็กน้อย
            Vector3 size = (max - min);
            if (size.y < 0.02f) size.y = 0.05f;

            var bc = root.AddComponent<BoxCollider>();
            bc.center = (min + max) * 0.5f;
            bc.size   = size;

            // (ถ้าอยากเช็คใน Log ให้ปลดคอมเมนต์บรรทัดล่างนี้)
            // Plugin.L.LogInfo($"[Collider] Added BoxCollider center={bc.center} size={bc.size}");
        }

        private void SnapBottomToGround(GameObject go)
        {
            // disabled: we allow floating placement
            return;
        }

        private void SavePlaced()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("v1");
                for (int i = 0; i < _spawned.Count; i++)
                {
                    var go = _spawned[i]; if (go == null) continue;
                    Vector3 p = go.transform.position; Vector3 e = go.transform.rotation.eulerAngles;
                    sb.AppendFormat(CultureInfo.InvariantCulture, "{0},{1},{2}|{3},{4},{5}\n", p.x, p.y, p.z, e.x, e.y, e.z);
                }
                File.WriteAllText(Plugin.SavePath, sb.ToString());
                Plugin.L.LogInfo("Saved placed objects -> " + Plugin.SavePath);
            }
            catch (Exception ex) { Plugin.L.LogError("SavePlaced failed: " + ex); }
        }
        private void LoadPlaced()
        {
            try
            {
                if (!File.Exists(Plugin.SavePath)) { Plugin.L.LogInfo("No save file yet."); return; }
                string[] lines = File.ReadAllLines(Plugin.SavePath);
                if (lines.Length == 0) return;

                int start = lines[0].StartsWith("v", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                int loaded = 0;
                for (int i = start; i < lines.Length; i++)
                {
                    string line = lines[i].Trim(); if (string.IsNullOrEmpty(line)) continue;
                    string[] parts = line.Split('|'); if (parts.Length != 2) continue;
                    string[] p3 = parts[0].Split(','); string[] e3 = parts[1].Split(',');
                    if (p3.Length != 3 || e3.Length != 3) continue;

                    float px, py, pz, ex, ey, ez;
                    if (!float.TryParse(p3[0], NumberStyles.Float, CultureInfo.InvariantCulture, out px)) continue;
                    if (!float.TryParse(p3[1], NumberStyles.Float, CultureInfo.InvariantCulture, out py)) continue;
                    if (!float.TryParse(p3[2], NumberStyles.Float, CultureInfo.InvariantCulture, out pz)) continue;
                    if (!float.TryParse(e3[0], NumberStyles.Float, CultureInfo.InvariantCulture, out ex)) continue;
                    if (!float.TryParse(e3[1], NumberStyles.Float, CultureInfo.InvariantCulture, out ey)) continue;
                    if (!float.TryParse(e3[2], NumberStyles.Float, CultureInfo.InvariantCulture, out ez)) continue;

                    Vector3 pos = new Vector3(px, py, pz);
                    Quaternion rot = Quaternion.Euler(new Vector3(ex, ey, ez));
                    PlaceSolid(pos, rot, false);
                    loaded++;
                }
                Plugin.L.LogInfo("Loaded " + loaded + " placed objects.");
            }
            catch (Exception ex) { Plugin.L.LogError("LoadPlaced failed: " + ex); }
        }

        private void DumpDebugToLog()
        {
            bool inHouse = IsHouseScene();
            Transform p = FindPlayer();
            string scene = ActiveSceneName();

            string playerName = (p != null ? p.name : "null");
            string playerPos  = (p != null ? p.position.ToString() : "-");

            Plugin.L.LogInfo("[DebugDump] Scene=" + scene
                + " inHouse=" + inHouse
                + " player=" + playerName
                + " pos=" + playerPos);

            string ghostName = (_ghost != null ? _ghost.name : "null");
            Plugin.L.LogInfo("[DebugDump] ghost=" + ghostName
                + " stable=" + _hasStablePos
                + " lastStable=" + _lastStablePos.ToString()
                + " yOff=" + _ghostYOffset.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                + " yaw="  + _yaw.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));

            float remain = Mathf.Max(0f, _toastUntil - Time.time);
            Plugin.L.LogInfo("[DebugDump] toast='" + (_toastText ?? "")
                + "' remain=" + remain.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                + "s color=" + _toastColor.ToString());

            // ==== เพิ่ม: ฟอนต์จากบันเดิล/แมททีเรียล/เชดเดอร์/รายการ asset ====
            try { FontBundle.DumpDiagnostics(Plugin.L); } catch {}
        }



        // =============== DEBUG DUMP ===============
        private string DumpDebugSnapshot()
        {
            var sb = new StringBuilder(4096);

            // เวลา/ฉาก
            string scene = SafeGetSceneName();
            sb.AppendLine("=== Tk/HousDecor Debug Snapshot ===");
            sb.AppendLine(System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("Scene: " + scene);

            // สถานะ in-house
            bool inHouse = false;
            try { inHouse = IsHouseScene(); } catch {}
            sb.AppendLine("IsHouseScene(): " + inHouse);

            // ผู้เล่น
            var player = SafeFindPlayer();
            if (player != null)
            {
                var p = player.position;
                sb.AppendLine(string.Format("Player pos: ({0:F2},{1:F2},{2:F2})", p.x, p.y, p.z));
                sb.AppendLine(string.Format("Player fwd: ({0:F2},{1:F2},{2:F2})", player.forward.x, player.forward.y, player.forward.z));
            }
            else sb.AppendLine("Player: <null>");

            // Ghost / ไฮไลท์
            try
            {
                if (_ghost != null)
                {
                    var g = _ghost.transform.position;
                    sb.AppendLine(string.Format("Ghost pos:  ({0:F2},{1:F2},{2:F2})", g.x, g.y, g.z));
                    sb.AppendLine("Ghost yaw: " + (_lastYawForStable + _yaw).ToString("F1"));
                }
                else sb.AppendLine("Ghost: <null>");
            } catch {}

            // ค่าฐานการคำนวณตำแหน่ง
            try
            {
                sb.AppendLine("_hasStablePos: " + _hasStablePos);
                var s = _lastStablePos;
                sb.AppendLine(string.Format("_lastStablePos: ({0:F2},{1:F2},{2:F2})", s.x, s.y, s.z));
                sb.AppendLine("_ghostYOffset: " + _ghostYOffset.ToString("F2"));
            } catch {}

            // โหมด/เทมเพลต
            try
            {
                sb.AppendLine("_placing: " + _placing);
                sb.AppendLine("_placeAsTrigger: " + _placeAsTrigger);
                sb.AppendLine("DEFAULT_TEMPLATE_NAME: " + DEFAULT_TEMPLATE_NAME);
                sb.AppendLine("_basketTemplate: " + (_basketTemplate != null ? _basketTemplate.name : "<null>"));
            } catch {}

            // Toast state
            try
            {
                sb.AppendLine("Toast text: " + (_toastText ?? "<null>"));
                sb.AppendLine("Toast color: " + _toastColor);
                sb.AppendLine("Toast remain: " + System.Math.Max(0f, _toastUntil - Time.time).ToString("F2") + "s");
            } catch {}

            // Probe เรขาคณิตรอบผู้เล่น
            try
            {
                if (player != null) sb.Append(ProbeInteriorGeometry(player));
            } catch {}

            // รายชื่อคอลลิเดอร์ใกล้ ghost
            try
            {
                if (_ghost != null)
                {
                    var g = _ghost.transform.position;
                    var cols = Physics.OverlapSphere(g, 1.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                    sb.AppendLine("Near colliders @ghost r=1.0:");
                    for (int i = 0; i < cols.Length; i++)
                    {
                        var c = cols[i];
                        sb.AppendLine($"  - {c.name} (layer={c.gameObject.layer})");
                    }
                }
            } catch {}

            // ===== เขียนไฟล์ไว้ที่ BepInEx/config =====
            string debugDir = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "GBZLLEMods_Debug");
            if (!Directory.Exists(debugDir)) Directory.CreateDirectory(debugDir);
            string file = "Tk_HouseDecor_debug_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
            string path = System.IO.Path.Combine(debugDir, file);
            File.WriteAllText(path, sb.ToString());
            try { Plugin.L.LogInfo("[DebugDump] wrote: " + path); } catch {}
            return path;
        }


        // ---------- helpers สำหรับ debug ----------
        private string SafeGetSceneName()
        {
            try
            {
                var s = ActiveSceneName();
                return string.IsNullOrEmpty(s) ? "<none>" : s;
            } catch { return "<error>"; }
        }
        private Transform SafeFindPlayer()
        {
            try { return FindPlayer(); } catch { return null; }
        }

        // ยิงเรย์ขึ้น/ลง + 4 ทิศ เพื่อดูว่ามีเพดาน/พื้น/ผนังไหม
        private string ProbeInteriorGeometry(Transform p)
        {
            var sb = new StringBuilder(256);
            sb.AppendLine("Interior probe (3m):");
            RaycastHit h;

            bool ceil = Physics.Raycast(p.position + Vector3.up * 0.05f, Vector3.up, out h, 3.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            sb.AppendLine("  Ceiling: " + ceil + (ceil ? $" @y={h.point.y:F2} normalY={h.normal.y:F2}" : ""));

            bool floor = Physics.Raycast(p.position + Vector3.up * 0.50f, Vector3.down, out h, 3.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            sb.AppendLine("  Floor:   " + floor + (floor ? $" @y={h.point.y:F2} normalY={h.normal.y:F2}" : ""));

            int walls = 0;
            if (Physics.Raycast(p.position + Vector3.up * 1.0f, p.forward, out h, 3.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))  { if (System.Math.Abs(h.normal.y) < 0.25f) walls++; }
            if (Physics.Raycast(p.position + Vector3.up * 1.0f, -p.forward, out h, 3.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) { if (System.Math.Abs(h.normal.y) < 0.25f) walls++; }
            if (Physics.Raycast(p.position + Vector3.up * 1.0f, p.right, out h, 3.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))    { if (System.Math.Abs(h.normal.y) < 0.25f) walls++; }
            if (Physics.Raycast(p.position + Vector3.up * 1.0f, -p.right, out h, 3.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))   { if (System.Math.Abs(h.normal.y) < 0.25f) walls++; }
            sb.AppendLine("  Walls(±x/z <=3m): " + walls);

            return sb.ToString();
        }


        private GameObject EnsureRenderableTemplate(GameObject candidate)
        {
            if (candidate == null) return null;

            // ถ้าโหนดนี้มี Renderer อยู่ในลูก ๆ อยู่แล้วก็ใช้เลย
            var has = candidate.GetComponentsInChildren<Renderer>(true);
            if (has != null && has.Length > 0) return candidate;

            // ลองไล่ขึ้นบน 3 ชั้น เผื่อ Renderer อยู่ระดับบน
            Transform t = candidate.transform;
            string rootName = t.root.name.ToLowerInvariant();
            // ถ้ารากดูเป็น Avatar/Manager จะไม่ไต่ขึ้น เพื่อเลี่ยงไปเกาะซิงเกิลตัน
            if (!(rootName.Contains("avatar") || rootName.Contains("make") || rootName.Contains("maker") || rootName.Contains("manager")))
            {
                for (int up = 0; up < 3 && t.parent != null; up++)
                {
                    t = t.parent;
                    has = t.GetComponentsInChildren<Renderer>(true);
                    if (has != null && has.Length > 0) return t.gameObject;
                }
            }

            // สแกนทั้งฉาก: เลือก Renderer ที่ชื่อสื่อถึง "basket" และอยู่ใกล้ candidate สุด
            Transform sceneRoot = candidate.transform.root;
            var allR = sceneRoot.GetComponentsInChildren<Renderer>(true);
            Transform best = null; float bestScore = float.PositiveInfinity;
            for (int i = 0; i < allR.Length; i++)
            {
                var r = allR[i];
                float d = (r.transform.position - candidate.transform.position).sqrMagnitude;
                bool nameOk = NameLooksLikeBasket(r.gameObject.name);
                float score = d + (nameOk ? 0f : 10000f);
                if (score < bestScore) { best = r.transform; bestScore = score; }
            }
            return best != null
                ? (best.parent != null ? best.parent.gameObject : best.gameObject)
                : null;
        }

        private void RemoveAllPlacedCubes()
        {
            int removed = 0;
            for (int i = _spawned.Count - 1; i >= 0; i--)
            {
                var go = _spawned[i];
                if (go == null) { _spawned.RemoveAt(i); continue; }

                // ลบเฉพาะคิวบ์ fallback ที่เราตั้งชื่อไว้
                if (go.name.Contains("Tk_PlacedCube"))
                {
                    GameObject.Destroy(go);
                    _spawned.RemoveAt(i);
                    removed++;
                }
            }
            Plugin.L.LogInfo("[Cleanup] Removed " + removed + " placed cubes.");
            SavePlaced(); // อัปเดตไฟล์เซฟหลังลบ
        }

        // พยายามจำ style ของ HUD จริงในเกม (ครั้งเดียวแล้วแคช)
        // เราจะใช้ฟอนต์/แมททีเรียลนี้กับ toast เพื่อให้มองเห็นแน่นอน
        private void CacheHudTMPStyle()
        {
            if (_tmpFontFromHUD != null && _tmpMatFromHUD != null)
                return;

            // ไปสแกน TextMeshProUGUI ที่มีอยู่ในฉากตอนนี้
            var tmps = GameObject.FindObjectsOfType<TextMeshProUGUI>(true);
            for (int i = 0; i < tmps.Length; i++)
            {
                var t = tmps[i];
                if (t == null) continue;

                // เอาอันแรก ๆ พอแล้ว เพราะทุก HUD ในเกมมักใช้ฟอนต์/แมททีเรียลเดียวกัน
                if (_tmpFontFromHUD == null && t.font != null)
                    _tmpFontFromHUD = t.font;

                if (_tmpMatFromHUD == null && t.fontSharedMaterial != null)
                    _tmpMatFromHUD = t.fontSharedMaterial;

                if (_tmpFontFromHUD != null && _tmpMatFromHUD != null)
                    break;
            }
        }

        // ------------------------------------------------------
        // TOAST (TMP overlay at top of screen)
        // ------------------------------------------------------

        // พยายามดึงฟอนต์/แมททีเรียลจาก HUD จริงของเกม เพื่อให้หน้าตาเนียนกับ UI เดิม
        private void GrabHUDStyleIfNeeded()
        {
            if (_tmpFontFromHUD != null && _tmpMatFromHUD != null) return;

            try
            {
                // 1) ลองหาข้อความบน HUD ปัจจุบัน (เวลา วันในเกม ฯลฯ)
                var labels = GameObject.FindObjectsOfType<TextMeshProUGUI>(true);
                for (int i = 0; i < labels.Length; i++)
                {
                    var lbl = labels[i];
                    if (lbl == null) continue;
                    if (_tmpFontFromHUD == null && lbl.font != null)
                        _tmpFontFromHUD = lbl.font;
                    if (_tmpMatFromHUD == null && lbl.fontMaterial != null)
                        _tmpMatFromHUD = lbl.fontMaterial;
                    if (_tmpFontFromHUD != null && _tmpMatFromHUD != null)
                        break;
                }

            try
            {
                // โค้ดเดิม
                // [BundleOnly] ปิดการตั้งค่าจาก HUD/Resources ทั้งหมด
                _tmpFontFromHUD = null;
                _tmpMatFromHUD  = null;
            }
            catch { } // หรือ catch (Exception ex) { /* handle error */ }
        }

        // สร้าง Canvas + BG + TMP Text หนึ่งชุดด้านบนจอ
        private void EnsureToastCanvas()
        {
            if (_toastGO != null) return;

            // [BundleOnly] ไม่ดึงฟอนต์/แมทจาก HUD/OS ใด ๆ

            _toastGO = new GameObject("Tk_ToastHUD");
            _toastGO.hideFlags = HideFlags.HideAndDontSave;

            _toastCanvas = _toastGO.AddComponent<Canvas>();
            _toastCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _toastCanvas.sortingOrder = 9999; // ให้อยู่หน้าสุด

            // ให้สเกล UI อยู่ประมาณเดียวกับ HUD เกม
            var scaler = _toastGO.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 1f;

            _toastGO.AddComponent<GraphicRaycaster>(); // เผื่ออนาคตอยากคลิก ไม่เสียหาย

            // ----- BG panel -----
            var bgGO = new GameObject("ToastBG");
            bgGO.transform.SetParent(_toastGO.transform, false);
            _toastBG = bgGO.AddComponent<Image>();
            _toastBG.color = new Color(0f, 0f, 0f, 0.4f); // ดำโปร่งใส
            var bgRT = _toastBG.rectTransform;
            // ยึดชิดขอบบนเต็มแนวกว้าง สูง ~64px
            bgRT.anchorMin = new Vector2(0f, 1f);
            bgRT.anchorMax = new Vector2(1f, 1f);
            bgRT.pivot     = new Vector2(0.5f, 1f);
            bgRT.anchoredPosition = new Vector2(0f, 0f);
            bgRT.sizeDelta = new Vector2(0f, 64f);

            // ----- TMP text -----
            var txtGO = new GameObject("ToastText");
            txtGO.transform.SetParent(bgGO.transform, false);

            _toastTMP = txtGO.AddComponent<TextMeshProUGUI>();
            var txtRT = _toastTMP.rectTransform;
            txtRT.anchorMin = new Vector2(0f, 0f);
            txtRT.anchorMax = new Vector2(1f, 1f);
            txtRT.pivot     = new Vector2(0.0f, 0.5f);
            // padding ซ้าย/ขวา/บน/ล่าง
            txtRT.offsetMin = new Vector2(20f, 10f);   // left,bottom
            txtRT.offsetMax = new Vector2(-20f, -10f); // right,top

            // --- enforce bundle TMP --- (Bundle-only: ไม่ใช้ฟอนต์/แมทจาก HUD/OS/Arial)
            try
            {
                var bundleTMP = FontBundle.TMP;
                var bundleMat = FontBundle.TMPMat != null
                    ? FontBundle.TMPMat
                    : (bundleTMP != null ? bundleTMP.material : null);

                if (bundleTMP != null)
                    _toastTMP.font = bundleTMP;

                if (bundleMat != null)
                    _toastTMP.fontSharedMaterial = bundleMat;

                // ค่าพื้นฐานให้อ่านง่าย
                _toastTMP.alignment = TextAlignmentOptions.MidlineLeft;
                _toastTMP.fontSize  = 24f;
                _toastTMP.raycastTarget = false;
            }

            _toastTMP.alignment = TextAlignmentOptions.MidlineLeft;
            _toastTMP.enableWordWrapping = true;
            _toastTMP.fontSize = 32f;
            _toastTMP.color = Color.white;
            _toastTMP.text  = "";

            // ===== [BundleOnly] เลือกฟอนต์จาก Bundle เท่านั้น =====
            TMPro.TMP_FontAsset chosenTMP = FontBundle.IsReadyTMP ? FontBundle.TMP : null;

            // apply (BundleOnly)
            if (chosenTMP != null)
            {
                _toastTMP.font = chosenTMP;
                // ใช้แมทจากบันเดิลถ้ามี
                if (FontBundle.TMPMat != null)
                    _toastTMP.fontSharedMaterial = FontBundle.TMPMat;
            }
            else
            {
                // ไม่มีฟอนต์ในบันเดิล → ไม่แสดงข้อความ/รอจนกว่าจะพร้อม
                _toastTMP.text = "";
            }

            // หลังสร้าง _toastTMP แล้ว ให้บังคับเซ็ตฟอนต์ของเรา (อย่าสับสนกับตัวแปร string _toastText)
            if (FontBundle.IsReadyTMP && _toastTMP != null)
            {
                _toastTMP.font = FontBundle.TMP;
                if (FontBundle.TMPMat != null)
                    _toastTMP.fontSharedMaterial = FontBundle.TMPMat; // fallback เป็น fontMaterial ถ้าจำเป็นในที่อื่น
                Plugin.L.LogInfo("[ToastHUD] Applied bundle TMP to ToastText(TMP) at init.");
            }



            // log สุดท้ายเพื่อยืนยันค่าที่ใช้จริง
            try
            {
                Plugin.L.LogInfo("[ToastFont/FirstPass] font=" + (_toastTMP.font ? _toastTMP.font.name : "<null>")
                    + " mat=" + ((_toastTMP.fontSharedMaterial != null) ? _toastTMP.fontSharedMaterial.name : "<null>"));
            }
            catch {}



                        // [BundleOnly] ใช้เฉพาะฟอนต์/แมทจากบันเดิล
            if (FontBundle.IsReadyTMP && FontBundle.TMP != null)
            {
                _toastTMP.font = FontBundle.TMP;
                if (FontBundle.TMPMat != null)
                    _toastTMP.fontSharedMaterial = FontBundle.TMPMat;
            }
            else
            {
                _toastTMP.text = ""; // รอจนโหลดบันเดิลสำเร็จ
            }


            try
            {
                Plugin.L.LogInfo("[ToastFont/Final] font=" + (_toastTMP.font ? _toastTMP.font.name : "<null>")
                    + " mat=" + ((_toastTMP.fontSharedMaterial != null) ? _toastTMP.fontSharedMaterial.name : "<null>"));
            }
            catch {}

            // เริ่มต้นซ่อน (ไม่ต้องมีแถบดำค้างบนจอ)
            _toastBG.enabled  = false;
            _toastTMP.enabled = false;
        }

        // sync ให้ข้อความ toast โชว์/ซ่อนตามเวลา _toastUntil
        private void SyncToastCanvas()
        {
            if (_toastGO == null || _toastTMP == null || _toastBG == null)
                return;

            bool visible = (Time.time <= _toastUntil) && !string.IsNullOrEmpty(_toastText);

            try {
                // VERBOSE toggle: ปิดดีฟอลต์เพื่อลดสแปม
                const bool TOAST_VERBOSE = false;
                if (TOAST_VERBOSE)
                {
                    bool __changed =
                        (visible != __toastLog_prevVisible)
                        || (Mathf.Abs(_toastUntil - __toastLog_prevUntil) > 0.01f)
                        || !string.Equals(_toastText, __toastLog_prevText);

                    if (__changed)
                    {
                        Plugin.L.LogInfo("[ToastSync] visible=" + visible
                            + " now=" + Time.time.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                            + " until=" + _toastUntil.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                            + " textEmpty=" + string.IsNullOrEmpty(_toastText));
                        __toastLog_prevVisible = visible;
                        __toastLog_prevUntil   = _toastUntil;
                        __toastLog_prevText    = _toastText;
                    }

                }

            } catch {}


            if (!visible)
            {
                _toastBG.enabled  = false;
                _toastTMP.enabled = false;
                return;
            }

            _toastBG.enabled  = true;
            _toastTMP.enabled = true;

            // Bundle-only: ถ้าฟอนต์ยังไม่พร้อม ให้แสดง BG ไว้ก่อน ซ่อนแค่ตัวอักษร
            if (!FontBundle.IsReadyTMP || FontBundle.TMP == null)
            {
                if (_toastBG)  _toastBG.enabled  = true;   // ให้กรอบขึ้นได้
                if (_toastTMP) _toastTMP.enabled = false;  // ซ่อนตัวอักษรจนกว่าฟอนต์พร้อม
                return;
            }


            var chosenTMP = FontBundle.TMP;
            var chosenMat = FontBundle.TMPMat != null ? FontBundle.TMPMat : FontBundle.TMP.material;

            _toastTMP.enabled = true;
            _toastBG.enabled  = true;

            _toastTMP.font = chosenTMP;
            try 
            { 
                if (chosenMat != null) _toastTMP.fontSharedMaterial = chosenMat; 
            } 
            catch { } // หรือ catch (Exception ex) { /* handle error */ }

            _toastTMP.text  = _toastText;
            _toastTMP.color = _toastColor;
        }

        // เรียกใช้เวลาที่เราต้องการแจ้งเตือนผู้เล่น
        private void ShowToast(string msg, Color col, float seconds)
        {
            _toastText  = msg;
            _toastColor = col;
            _toastUntil = Time.time + seconds;

            // อัปเดตทันทีรอบนี้ด้วย เผื่อเรียก ShowToast กลางเฟรมก่อน Update() รัน
            EnsureToastCanvas();
            SyncToastCanvas();

            try { Plugin.L.LogInfo("[Toast] " + msg); } catch {}
        }


        // หาฟอนต์ + แมททีเรียลจาก HUD จริงของเกม
        // [BundleOnly] ไม่ใช้ OS/HUD/Arial ใด ๆ สำหรับ Legacy GUI
        private Font GetToastFont()
        {
            // [BundleOnly] ไม่ใช้ OS/HUD/Arial ใด ๆ สำหรับ Legacy GUI
            return null;
        }



        // เรียกหลัง Update() ทุกเฟรม ให้ ToastCanvas ตามทันข้อความล่าสุด
        private void LateUpdate()
        {
            SyncToastCanvas();
        }

        // fallback renderer ถ้า Canvas ยังไม่ขึ้นทันเฟรมแรก
        private void OnGUI()
        {
            // --- NEW: fallback key catcher (works even when UI has focus) ---
            try {
                var e = Event.current;
                if (e != null && e.type == EventType.KeyDown)
                {
                    if (e.keyCode == KeyCode.I || e.keyCode == KeyCode.F9)
                    { if (ShouldFireDbg()) { try { DumpDebugToLog(); ShowToast("Debug dumped to log.", Color.yellow, 2f); } catch {} } e.Use(); }
                    else if (e.keyCode == KeyCode.G || e.keyCode == KeyCode.F10)
                    { if (ShouldFireDbg()) { try { FontBundle.DumpFontDiagnostics(); ShowToast("Font diagnostics dumped.", Color.yellow, 2f); } catch {} } e.Use(); }
                    else if (e.keyCode == KeyCode.K || e.keyCode == KeyCode.F11)
                    { if (ShouldFireDbg()) { try { if (_placing) InspectHighlightSpot(); else DumpAreaSignature(); ShowToast("Probe logged.", Color.yellow, 2f); } catch {} } e.Use(); }
                }
            } catch {}

            // --- existing toast renderer ---
            if (Time.unscaledTime >= _toastUntil) return;
            if (string.IsNullOrEmpty(_toastText)) return;

            if (_toastStyle == null)
            {

                _toastStyle = new GUIStyle(GUI.skin.label);
                _toastStyle.alignment = TextAnchor.UpperCenter;
                _toastStyle.fontSize  = 24;
                _toastStyle.richText  = false;
                _toastStyle.wordWrap  = false;
                _toastStyle.clipping  = TextClipping.Overflow;

                // สีตามที่ส่งเข้ามา (เหลือง=ดี, แดง=error)
                _toastStyle.normal.textColor =
                    (_toastColor.a <= 0f ? Color.white : _toastColor);

                // ใช้ฟอนต์ที่เราหารองรับไทย/เอเชีย (Bundle-Only: ไม่มี fallback OS/Arial)
                Font f = GetToastFont();
                if (f != null)
                    _toastStyle.font = f;

            }
            else
            {
                // อัปเดตสีทุกเฟรม (กรณีข้อความใหม่เปลี่ยนสี)
                _toastStyle.normal.textColor =
                    (_toastColor.a <= 0f ? Color.white : _toastColor);
            }

            // วางข้อความกึ่งกลางบนจอ (padding ~8px ลงมาจากขอบบน)
            Rect rect = new Rect(0, 8, Screen.width, 40);
            GUI.Label(rect, _toastText, _toastStyle);
        }


        // ---- ใช้กับ UnityEngine.UI.Text (forward ไปยัง FontBundle)
        public static void ApplyTo(Text uiText) => GBZLLEMods.FontBundle.ApplyTo(uiText);

        // ---- ใช้กับ TMP (forward ไปยัง FontBundle)
        public static void ApplyTo(TMP_Text tmp) => GBZLLEMods.FontBundle.ApplyTo(tmp);

    }

    [HarmonyPatch(typeof(TMPro.TMP_Settings), "get_defaultFontAsset")]
    static class Hook_TMP_Settings_get_default
    {
        // NOTE: defaultFontAsset เป็น static getter — ไม่มี __instance
        static void Postfix(ref TMPro.TMP_FontAsset __result)
        {
            if (GBZLLEMods.FontBundle.TMP != null)
                __result = GBZLLEMods.FontBundle.TMP;
        }
    }
    
    
    // ======================= LLE FONT DEBUG SUITE =======================
    public static class LLEFontDebug
    {
        // ใส่ชื่อไฟล์บันเดิลของเรา (ไม่ยุ่งกับของเกม)
        // จะลองหลาย path อัตโนมัติใต้โฟลเดอร์ปลั๊กอิน
        private static readonly string[] CandidateNames = new[]
        {
            "lle_fonts.bundle",   // ถ้าสร้างแบบ .bundle
            "lle_fonts",          // ถ้า build ออกมาไม่มีนามสกุล
            "fonts_lle.bundle",
            "fonts_lle"
        };

        public static AssetBundle LoadedBundle;
        public static TMP_FontAsset LoadedTMP;
        public static Material LoadedMat;

        // =========== STEP 1: สแกนหาไฟล์ =========== 
        public static void ProbeBundlePaths()
        {
            var root = BepInEx.Paths.PluginPath;
            LogInfo($"[LLE/Font] Probe under: {root}");
            foreach (var name in CandidateNames)
            {
                var candidates = new[]{
                    Path.Combine(root, "GBZ.LLE", "Fonts", name),
                    Path.Combine(root, "GBZLLE",   "Fonts", name),
                    Path.Combine(root, "Fonts", name),
                    Path.Combine(root, name),
                };
                foreach (var p in candidates)
                {
                    bool exists = File.Exists(p);
                    LogInfo($"[LLE/Font] candidate: {p} | exists={exists}");
                    if (exists)
                    {
                        var len = new FileInfo(p).Length;
                        LogInfo($"[LLE/Font] size={len} bytes");
                    }
                }
            }
        }

        // =========== STEP 2: โหลดบันเดิล + ไล่ชื่อแอสเซ็ตทั้งหมด ===========
        public static bool TryLoadBundleAndListAssets()
        {
            UnloadBundle(); // เคลียร์ของเดิมก่อน
            var root = BepInEx.Paths.PluginPath;

            foreach (var name in CandidateNames)
            {
                foreach (var p in new[]{
                    Path.Combine(root, "GBZ.LLE", "Fonts", name),
                    Path.Combine(root, "GBZLLE",   "Fonts", name),
                    Path.Combine(root, "Fonts", name),
                    Path.Combine(root, name),
                })
                {
                    if (!File.Exists(p)) continue;

                    LogInfo($"[LLE/Font] LoadFromFile: {p}");
                    var b = AssetBundle.LoadFromFile(p);
                    if (b == null)
                    {
                        LogWarn($"[LLE/Font] LoadFromFile failed: {p}");
                        continue;
                    }

                    LoadedBundle = b;
                    var names = b.GetAllAssetNames();
                    LogInfo($"[LLE/Font] Assets in bundle ({names.Length}):");
                    foreach (var n in names) LogInfo($"  - {n}");

                    // [BundleOnly/IL2CPP-safe] ไม่ใช้ LoadAllAssets — ไล่ชื่อแล้วโหลดเฉพาะชนิดที่ต้องการ
                    var namesIn = b.GetAllAssetNames();
                    LoadedTMP = null; LoadedMat = null;

                    foreach (var n in namesIn)
                    {
                        if (LoadedTMP == null) {
                            try { LoadedTMP = b.LoadAsset<TMP_FontAsset>(n); } catch {}
                        }
                        if (LoadedMat == null) {
                            try {
                                var m = b.LoadAsset<Material>(n);
                                if (m && m.shader && m.shader.name.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0)
                                    LoadedMat = m;
                            } catch {}
                        }
                        if (LoadedTMP != null && LoadedMat != null) break;
                    }


                    // [Fix CS0103] Removed leftover 'all.*' usage.
                    // We already loaded TMP & Material explicitly via namesIn loop above.
                    // (Bundle-only / IL2CPP-safe — no LoadAllAssets fallback here.)

                    if (LoadedTMP != null)
                    {
                        LogInfo($"[LLE/Font] TMP ok: {LoadedTMP.name} | atlas={LoadedTMP.atlasTexture?.name}");
                    }
                    else
                    {
                        LogWarn($"[LLE/Font] TMP not found in bundle");
                    }

                    if (LoadedMat != null)
                    {
                        LogInfo($"[LLE/Font] Mat ok: {LoadedMat.name} | shader={LoadedMat.shader?.name}");
                    }
                    else
                    {
                        LogWarn($"[LLE/Font] Mat not found in bundle");
                    }

                    return true;
                }
            }

            LogWarn("[LLE/Font] No bundle file found in candidate paths.");
            return false;
        }

        // =========== STEP 3: สร้าง HUD ทดสอบ (ใช้ฟอนต์เราเท่านั้น) ===========
        private static GameObject _hudGO;

        public static void CreateSelfTestHUD()
        {
            if (LoadedTMP == null)
            {
                LogWarn("[LLE/Font] CreateSelfTestHUD: no TMP loaded yet. Run [2] first.");
                return;
            }

            if (_hudGO != null)
            {
                LogInfo("[LLE/Font] HUD already exists.");
                return;
            }

            // Canvas
            _hudGO = new GameObject("LLE_FontHUD");
            GameObject.DontDestroyOnLoad(_hudGO);
            var canvas = _hudGO.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _hudGO.AddComponent<CanvasScaler>();
            _hudGO.AddComponent<GraphicRaycaster>();

            var textGO = new GameObject("LLE_FontHUD_Text");
            textGO.transform.SetParent(_hudGO.transform, false);
            var tmp = textGO.AddComponent<TextMeshProUGUI>();
            tmp.font = LoadedTMP;
            if (LoadedMat != null) tmp.fontMaterial = LoadedMat;
            tmp.text = "LLE Font Self-Test: สวัสดีครับ ✓";
            tmp.enableWordWrapping = false;
            tmp.fontSize = 28;
            tmp.alignment = TextAlignmentOptions.TopLeft;

            var rt = tmp.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0, 1);
            rt.anchorMax = new Vector2(0, 1);
            rt.pivot     = new Vector2(0, 1);
            rt.anchoredPosition = new Vector2(20, -20);

            LogInfo("[LLE/Font] HUD created (overlay uses ONLY our bundle font).");
        }

        public static void DestroySelfTestHUD()
        {
            if (_hudGO != null)
            {
                UnityEngine.Object.Destroy(_hudGO);
                _hudGO = null;
                LogInfo("[LLE/Font] HUD destroyed.");
            }
        }

        public static void UnloadBundle()
        {
            LoadedTMP = null;
            LoadedMat = null;
            if (LoadedBundle != null)
            {
                LogInfo("[LLE/Font] Unload bundle.");
                LoadedBundle.Unload(unloadAllLoadedObjects: false);
                LoadedBundle = null;
            }
        }

        // ————— log helpers —————
        private static void LogInfo(string s) 
        { 
            BepInEx.Logging.Logger.CreateLogSource("GBZ.LLE").LogInfo(s); 
        }
        private static void LogWarn(string s) 
        { 
            BepInEx.Logging.Logger.CreateLogSource("GBZ.LLE").LogWarning(s); 
        }
    }

    // ตัวขับปุ่มดีบัก (ไม่ยุ่งกับระบบเกมอื่น ๆ)
    public class LLE_DebugDriver : MonoBehaviour
    {
        public LLE_DebugDriver(System.IntPtr ptr) : base(ptr) {}

        void Update()
        {
            // Num1: สแกน path บันเดิลและรายงานการมีอยู่/ขนาด
            if (Input.GetKeyDown(KeyCode.Alpha1))
                LLEFontDebug.ProbeBundlePaths();

            // Num2: โหลดบันเดิล + พิมพ์รายชื่อ assets + จับ TMP/Mat แรกที่เจอ
            if (Input.GetKeyDown(KeyCode.Alpha2))
                LLEFontDebug.TryLoadBundleAndListAssets();

            // Num3: สร้าง HUD ทดสอบ ที่ใช้ฟอนต์จากบันเดิลเรา (ไม่ยุ่ง UI เกม)
            if (Input.GetKeyDown(KeyCode.Alpha3))
                LLEFontDebug.CreateSelfTestHUD();

            // Num4: ปิด HUD + Unload บันเดิล
            if (Input.GetKeyDown(KeyCode.Alpha4))
            {
                LLEFontDebug.DestroySelfTestHUD();
                LLEFontDebug.UnloadBundle();
            }
        }
    }
}