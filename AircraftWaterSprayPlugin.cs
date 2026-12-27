using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

[assembly: AssemblyTitle("AircraftWaterSpray")]
[assembly: AssemblyProduct("Aircraft Low-Altitude Jet Water Spray")]
[assembly: AssemblyVersion("1.3.2.0")]
[assembly: AssemblyFileVersion("1.3.2.0")]

namespace AircraftWaterSpray
{
    internal enum SprayLayerKind
    {
        ExhaustRoosterTail = 0,
        LeftWingtipVortex = 1,
        RightWingtipVortex = 2
    }

    internal sealed class SprayTemplateSet
    {
        public ParticleSystem MistTemplate;
        public Material SurfaceTrailSourceMaterial;
        public string MistSourceName;
        public string TrailMaterialSourceName;
    }

    internal sealed class JetSprayEmitter
    {
        public SprayLayerKind Kind;
        public Transform Transform;
        public ParticleSystem System;
        public ParticleSystem.MainModule Main;
        public ParticleSystem.EmissionModule Emission;
        public ParticleSystem.ShapeModule Shape;
        public ParticleSystem.LimitVelocityOverLifetimeModule LimitVelocity;
        public Color BaseColor;
    }

    internal struct TrailSlice
    {
        public Vector3 CenterLocal;
        public Vector3 ForwardLocal;
        public Vector3 RightLocal;
        public float BirthTime;
        public float Lifetime;
        public float BaseHalfWidth;
        public float ExpandMultiplier;
        public float Intensity;
        public float DistanceV;
        public bool StartsNewSegment;
    }

    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class AircraftWaterSprayPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.aircraftwaterspray.nuclearoption";
        public const string PluginName = "Aircraft Low-Altitude Jet Water Spray";
        public const string PluginVersion = "1.3.2";

        // Cached reflection fields for Nuclear Option 0.35 private members
        private static readonly FieldInfo ShipWakeParticlesField =
            AccessTools.Field(typeof(Ship), "wakeParticles");

        private static readonly Type WakeParticlesType =
            AccessTools.Inner(typeof(Ship), "WakeParticles");
        private static readonly FieldInfo WakeSystemField =
            WakeParticlesType != null ? AccessTools.Field(WakeParticlesType, "system") : null;

        private static readonly FieldInfo DownwashEffectWaterField =
            AccessTools.Field(typeof(DownwashEffect), "waterEffects");
        private static readonly FieldInfo DownwashWaterTransformField =
            AccessTools.Field(typeof(Downwash), "waterSprayTransform");

        internal static AircraftWaterSprayPlugin Instance;

        private Harmony _harmony;
        private bool _legacyInputAvailable = true;

        private SprayTemplateSet _templates;
        private Texture2D _sharedFoamTexture;
        private Material _sharedSurfaceTrailMaterial;
        private float _nextTemplateAttemptTime;

        // [General]
        private ConfigEntry<bool> _enabled;
        private ConfigEntry<KeyboardShortcut> _toggleKey;
        private ConfigEntry<bool> _playerOnly;

        // [Trigger]
        private ConfigEntry<float> _maxAltitude;
        private ConfigEntry<float> _minSpeed;
        private ConfigEntry<float> _fullIntensitySpeed;
        private ConfigEntry<float> _behindOffset;
        private ConfigEntry<float> _altitudeTrailSlope;

        // [Appearance]
        private ConfigEntry<bool> _enableSurfaceTrail;
        private ConfigEntry<bool> _enableExhaustPlume;
        private ConfigEntry<bool> _enableWingtipVortices;
        private ConfigEntry<float> _surfaceTrailWidth;
        private ConfigEntry<float> _surfaceTrailOpacity;
        private ConfigEntry<float> _surfaceTrailLifetime;
        private ConfigEntry<float> _sprayScale;
        private ConfigEntry<float> _sprayHeight;
        private ConfigEntry<float> _sprayDensity;
        private ConfigEntry<float> _sprayOpacity;
        private ConfigEntry<float> _sprayLifetimeMultiplier;

        // [Performance]
        private ConfigEntry<int> _maxParticlesPerSystem;

        // [Debug]
        private ConfigEntry<bool> _verboseLogging;

        internal bool IsActive => _enabled != null && _enabled.Value;
        internal bool PlayerOnly => _playerOnly != null && _playerOnly.Value;
        internal float MaxAltitude => _maxAltitude != null ? Mathf.Max(2f, _maxAltitude.Value) : 55f;
        internal float MinSpeed => _minSpeed != null ? Mathf.Max(1f, _minSpeed.Value) : 25f;
        internal float FullIntensitySpeed =>
            _fullIntensitySpeed != null ? Mathf.Max(MinSpeed + 5f, _fullIntensitySpeed.Value) : 160f;
        internal float BehindOffset => _behindOffset != null ? _behindOffset.Value : 8f;
        internal float AltitudeTrailSlope => _altitudeTrailSlope != null ? Mathf.Max(0f, _altitudeTrailSlope.Value) : 0.45f;

        internal bool EnableSurfaceTrail => _enableSurfaceTrail == null || _enableSurfaceTrail.Value;
        internal bool EnableExhaustPlume => _enableExhaustPlume == null || _enableExhaustPlume.Value;
        internal bool EnableWingtipVortices => _enableWingtipVortices == null || _enableWingtipVortices.Value;
        internal float SurfaceTrailWidth => _surfaceTrailWidth != null ? Mathf.Clamp(_surfaceTrailWidth.Value, 0.25f, 3.5f) : 1f;
        internal float SurfaceTrailOpacity => _surfaceTrailOpacity != null ? Mathf.Clamp(_surfaceTrailOpacity.Value, 0.1f, 2.5f) : 1f;
        internal float SurfaceTrailLifetime => _surfaceTrailLifetime != null ? Mathf.Clamp(_surfaceTrailLifetime.Value, 1.0f, 15f) : 4.5f;

        internal float SprayScale => _sprayScale != null ? Mathf.Clamp(_sprayScale.Value, 0.25f, 3.5f) : 1f;
        internal float SprayHeight => _sprayHeight != null ? Mathf.Clamp(_sprayHeight.Value, 0.25f, 3.0f) : 1f;
        internal float SprayDensity => _sprayDensity != null ? Mathf.Clamp(_sprayDensity.Value, 0.25f, 3.5f) : 1f;
        internal float SprayOpacity => _sprayOpacity != null ? Mathf.Clamp(_sprayOpacity.Value, 0.1f, 2.5f) : 1f;
        internal float SprayLifetimeMultiplier =>
            _sprayLifetimeMultiplier != null ? Mathf.Clamp(_sprayLifetimeMultiplier.Value, 0.25f, 3.0f) : 1f;
        internal int MaxParticlesPerSystem =>
            _maxParticlesPerSystem != null ? Mathf.Clamp(_maxParticlesPerSystem.Value, 200, 6000) : 1500;

        private void Awake()
        {
            Instance = this;

            _enabled = Config.Bind(
                "General",
                "Enabled",
                true,
                "Master switch: generates a continuous foaming water surface trail alongside turbulent 3D jet mist and wingtip-vortex curtains."
            );

            _toggleKey = Config.Bind(
                "General",
                "ToggleKey",
                new KeyboardShortcut(KeyCode.F11),
                "In-flight hotkey to toggle Aircraft Water Spray on/off."
            );

            _playerOnly = Config.Bind(
                "General",
                "PlayerOnly",
                false,
                "When true, only the local player's aircraft generates water spray. When false, all aircraft (player and AI) generate water spray."
            );

            _maxAltitude = Config.Bind(
                "Trigger",
                "MaxAltitude",
                55f,
                new ConfigDescription(
                    "Maximum altitude above water (meters) at which aircraft kick up jet water spray and surface trails.",
                    new AcceptableValueRange<float>(5f, 150f)
                )
            );

            _minSpeed = Config.Bind(
                "Trigger",
                "MinSpeed",
                25f,
                new ConfigDescription(
                    "Minimum horizontal airspeed (m/s) required to produce trailing jet spray.",
                    new AcceptableValueRange<float>(2f, 100f)
                )
            );

            _fullIntensitySpeed = Config.Bind(
                "Trigger",
                "FullIntensitySpeed",
                160f,
                new ConfigDescription(
                    "Horizontal airspeed (m/s) at which the jet spray plume and water trail reach full intensity.",
                    new AcceptableValueRange<float>(40f, 350f)
                )
            );

            _behindOffset = Config.Bind(
                "Trigger",
                "BehindOffset",
                8f,
                new ConfigDescription(
                    "Base distance behind the aircraft's tail (meters) where the exhaust blast hits the water.",
                    new AcceptableValueRange<float>(-5f, 40f)
                )
            );

            _altitudeTrailSlope = Config.Bind(
                "Trigger",
                "AltitudeTrailSlope",
                0.45f,
                new ConfigDescription(
                    "How far backward the water-impact point shifts per meter of altitude above the water.",
                    new AcceptableValueRange<float>(0f, 1.5f)
                )
            );

            _enableSurfaceTrail = Config.Bind(
                "Appearance",
                "EnableSurfaceTrail",
                true,
                "Enable the continuous foaming jet-wash ribbon trail directly on top of the water surface."
            );

            _enableExhaustPlume = Config.Bind(
                "Appearance",
                "EnableExhaustPlume",
                true,
                "Enable the billowing 3D rooster-tail water spray blasted upward and aft by the aircraft's jet wash."
            );

            _enableWingtipVortices = Config.Bind(
                "Appearance",
                "EnableWingtipVortices",
                true,
                "Enable twin outward-curling wingtip-vortex spray curtains (responds to bank angle so the low wing kicks up more spray)."
            );

            _surfaceTrailWidth = Config.Bind(
                "Appearance",
                "SurfaceTrailWidth",
                1.0f,
                new ConfigDescription(
                    "Width multiplier for the continuous foaming water-surface ribbon trail.",
                    new AcceptableValueRange<float>(0.3f, 3.0f)
                )
            );

            _surfaceTrailOpacity = Config.Bind(
                "Appearance",
                "SurfaceTrailOpacity",
                1.0f,
                new ConfigDescription(
                    "Opacity multiplier for the continuous water-surface trail.",
                    new AcceptableValueRange<float>(0.15f, 2.5f)
                )
            );

            _surfaceTrailLifetime = Config.Bind(
                "Appearance",
                "SurfaceTrailLifetime",
                4.5f,
                new ConfigDescription(
                    "How many seconds the continuous water-surface foam trail lingers and expands before fading out.",
                    new AcceptableValueRange<float>(1.2f, 12.0f)
                )
            );

            _sprayScale = Config.Bind(
                "Appearance",
                "SprayScale",
                1.0f,
                new ConfigDescription(
                    "Overall size multiplier for the 3D mist plumes.",
                    new AcceptableValueRange<float>(0.25f, 3.0f)
                )
            );

            _sprayHeight = Config.Bind(
                "Appearance",
                "SprayHeight",
                1.0f,
                new ConfigDescription(
                    "Multiplier for how high and forcefully the 3D jet spray plumes blast into the air.",
                    new AcceptableValueRange<float>(0.25f, 2.5f)
                )
            );

            _sprayDensity = Config.Bind(
                "Appearance",
                "SprayDensity",
                1.0f,
                new ConfigDescription(
                    "Particle emission rate multiplier for the 3D mist plumes.",
                    new AcceptableValueRange<float>(0.25f, 3.0f)
                )
            );

            _sprayOpacity = Config.Bind(
                "Appearance",
                "SprayOpacity",
                1.0f,
                new ConfigDescription(
                    "Opacity multiplier for the 3D mist plumes.",
                    new AcceptableValueRange<float>(0.2f, 2.5f)
                )
            );

            _sprayLifetimeMultiplier = Config.Bind(
                "Appearance",
                "SprayLifetimeMultiplier",
                1.0f,
                new ConfigDescription(
                    "Multiplier for how long the 3D billowing mist hangs in the air.",
                    new AcceptableValueRange<float>(0.25f, 3.0f)
                )
            );

            _maxParticlesPerSystem = Config.Bind(
                "Performance",
                "MaxParticlesPerSystem",
                1500,
                new ConfigDescription(
                    "Maximum active particles per 3D spray layer.",
                    new AcceptableValueRange<int>(300, 5000)
                )
            );

            _verboseLogging = Config.Bind(
                "Debug",
                "VerboseLogging",
                false,
                "Log template discovery and attachment details to BepInEx/LogOutput.log."
            );

            ApplyPatches();
            SceneManager.sceneLoaded += OnSceneLoaded;

            Logger.LogInfo($"{PluginName} v{PluginVersion} loaded (Nuclear Option 0.35).");
        }

        private void ApplyPatches()
        {
            _harmony = new Harmony(PluginGuid);

            PatchMethod(typeof(Aircraft), "Awake", Type.EmptyTypes,
                postfix: nameof(AircraftAwakePostfix));
        }

        private void PatchMethod(Type targetType, string methodName, Type[] parameters, string prefix = null, string postfix = null)
        {
            try
            {
                MethodInfo target = parameters != null
                    ? AccessTools.Method(targetType, methodName, parameters)
                    : AccessTools.Method(targetType, methodName);

                if (target == null)
                {
                    Logger.LogWarning($"Could not locate {targetType.Name}.{methodName}; patch skipped.");
                    return;
                }

                HarmonyMethod pre = prefix != null
                    ? new HarmonyMethod(AccessTools.Method(typeof(AircraftWaterSprayPlugin), prefix))
                    : null;
                HarmonyMethod post = postfix != null
                    ? new HarmonyMethod(AccessTools.Method(typeof(AircraftWaterSprayPlugin), postfix))
                    : null;

                _harmony.Patch(target, prefix: pre, postfix: post);
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Failed to patch {targetType.Name}.{methodName}: {ex.Message}");
            }
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            if (_harmony != null)
            {
                _harmony.UnpatchSelf();
                _harmony = null;
            }
            if (_sharedSurfaceTrailMaterial != null)
            {
                Destroy(_sharedSurfaceTrailMaterial);
                _sharedSurfaceTrailMaterial = null;
            }
            if (_sharedFoamTexture != null)
            {
                Destroy(_sharedFoamTexture);
                _sharedFoamTexture = null;
            }
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            _nextTemplateAttemptTime = 0f;
        }

        private void Update()
        {
            HandleToggleHotkey();
        }

        private void HandleToggleHotkey()
        {
            if (!_legacyInputAvailable || _toggleKey == null || _toggleKey.Value.MainKey == KeyCode.None)
                return;

            try
            {
                if (_toggleKey.Value.IsDown())
                {
                    _enabled.Value = !_enabled.Value;
                    string state = _enabled.Value ? "ENABLED" : "DISABLED";
                    Logger.LogInfo($"{PluginName}: {state}");
                    ShowHudNotice($"Aircraft Water Spray: {state}");
                }
            }
            catch (InvalidOperationException)
            {
                _legacyInputAvailable = false;
            }
            catch
            {
                // Ignore transient input errors.
            }
        }

        internal static void ShowHudNotice(string text)
        {
            try
            {
                if (SceneSingleton<AircraftActionsReport>.i != null)
                {
                    SceneSingleton<AircraftActionsReport>.i.ReportText(text, 3f);
                }
            }
            catch
            {
                // HUD may not exist in menu scenes.
            }
        }

        internal void Verbose(string message)
        {
            if (_verboseLogging != null && _verboseLogging.Value)
            {
                Logger.LogInfo(message);
            }
        }

        internal bool TryGetTemplates(out SprayTemplateSet templates)
        {
            if (_templates == null && Time.unscaledTime >= _nextTemplateAttemptTime)
            {
                _nextTemplateAttemptTime = Time.unscaledTime + 0.5f;
                ResolveTemplatesFromEncyclopedia();
            }

            templates = _templates;
            return _templates != null && (_templates.MistTemplate != null || _templates.SurfaceTrailSourceMaterial != null);
        }

        internal Material GetOrCreateSurfaceTrailMaterial()
        {
            if (_sharedSurfaceTrailMaterial != null)
                return _sharedSurfaceTrailMaterial;

            if (_sharedFoamTexture == null)
            {
                _sharedFoamTexture = GenerateSeamlessJetWakeFoamTexture(256, 512);
            }

            Material mat = null;
            Material sourceMat = _templates != null ? _templates.SurfaceTrailSourceMaterial : null;

            if (sourceMat != null)
            {
                mat = new Material(sourceMat);
                mat.name = "AircraftJetWakeSurfaceTrail_Mat";
            }
            else
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                    ?? Shader.Find("Universal Render Pipeline/Unlit")
                    ?? Shader.Find("Particles/Standard Unlit")
                    ?? Shader.Find("Sprites/Default");
                if (shader != null)
                {
                    mat = new Material(shader);
                    mat.name = "AircraftJetWakeSurfaceTrail_FallbackMat";
                }
            }

            if (mat == null)
                return null;

            // Bind our seamless longitudinal foam streak texture
            mat.mainTexture = _sharedFoamTexture;
            mat.mainTextureScale = Vector2.one;
            mat.mainTextureOffset = Vector2.zero;

            if (mat.HasProperty("_BaseMap"))
            {
                mat.SetTexture("_BaseMap", _sharedFoamTexture);
                mat.SetTextureScale("_BaseMap", Vector2.one);
                mat.SetTextureOffset("_BaseMap", Vector2.zero);
            }
            if (mat.HasProperty("_MainTex"))
            {
                mat.SetTexture("_MainTex", _sharedFoamTexture);
                mat.SetTextureScale("_MainTex", Vector2.one);
                mat.SetTextureOffset("_MainTex", Vector2.zero);
            }

            // Neutral white tint so per-vertex alpha + day/night lighting control brightness cleanly
            if (mat.HasProperty("_BaseColor"))
                mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_Color"))
                mat.SetColor("_Color", Color.white);

            // Disable particle-sheet flipbook, soft-particle depth fade (which would hide a flat ribbon
            // skimming 0.14m above the water!), and camera near fade
            if (mat.HasProperty("_SoftParticlesEnabled"))
                mat.SetFloat("_SoftParticlesEnabled", 0f);
            if (mat.HasProperty("_CameraFadingEnabled"))
                mat.SetFloat("_CameraFadingEnabled", 0f);
            if (mat.HasProperty("_FlipbookBlending"))
                mat.SetFloat("_FlipbookBlending", 0f);

            mat.DisableKeyword("_SOFTPARTICLES_ON");
            mat.DisableKeyword("_FADING_ON");
            mat.DisableKeyword("_FLIPBOOKBLENDING_ON");
            mat.DisableKeyword("_ALPHATEST_ON");

            // Standard URP transparent alpha blending, double-sided, no Z-write
            if (mat.HasProperty("_Surface"))
                mat.SetFloat("_Surface", 1f);
            if (mat.HasProperty("_Blend"))
                mat.SetFloat("_Blend", 0f);
            if (mat.HasProperty("_SrcBlend"))
                mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend"))
                mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (mat.HasProperty("_ZWrite"))
                mat.SetFloat("_ZWrite", 0f);
            if (mat.HasProperty("_Cull"))
                mat.SetFloat("_Cull", (float)CullMode.Off);

            mat.renderQueue = 3001;

            _sharedSurfaceTrailMaterial = mat;
            Verbose($"Created continuous water surface trail material (shader='{mat.shader?.name}').");
            return _sharedSurfaceTrailMaterial;
        }

        /// <summary>
        /// Generates a seamless-along-V, feathered-across-U turbulent sea-foam ribbon texture:
        /// - Twin brighter aerated ridges along the vortex/wash shoulders
        /// - Longitudinal wind-blown foam filaments & lacy sea-foam bubbles (no circles/ovals)
        /// - Noisy, softly feathered outer edges so the ribbon blends organically into the ocean
        /// </summary>
        private static Texture2D GenerateSeamlessJetWakeFoamTexture(int width, int height)
        {
            Texture2D tex = new Texture2D(width, height, TextureFormat.RGBA32, true, false);
            tex.name = "JetWakeFoamRibbonTex";
            tex.wrapModeU = TextureWrapMode.Clamp;
            tex.wrapModeV = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Bilinear;
            tex.anisoLevel = 8;

            Color32[] pixels = new Color32[width * height];

            for (int y = 0; y < height; y++)
            {
                float v = (float)y / height; // [0, 1), periodic

                for (int x = 0; x < width; x++)
                {
                    float u = (float)x / (width - 1); // [0, 1]
                    float centered = (u - 0.5f) * 2f; // [-1, 1]
                    float absC = Mathf.Abs(centered);

                    // Organic wavy edge distortion along V so ribbon borders aren't ruler-straight
                    float edgeWarp = (PeriodicFbm(u * 2.0f, v, 3, 6, 17) - 0.5f) * 0.22f;
                    float distFromCenter = Mathf.Clamp01(absC + edgeWarp);

                    // Transverse jet-wash density profile:
                    // - Outer edges smoothly taper to 0
                    // - Twin bright frothy shoulders at |c| ~ 0.42..0.72 (wingtip wash / displaced foam)
                    // - Turbulent streaked core down the center (slightly recessed like jet-parted water)
                    float outerMask = 1f - SmoothStep(0.55f, 1.0f, distFromCenter);
                    float shoulderRidge = Mathf.Exp(-Mathf.Pow((absC - 0.50f) / 0.24f, 2f));
                    float centerCore = Mathf.Exp(-Mathf.Pow(absC / 0.34f, 2f)) * 0.72f;
                    float profile = Mathf.Clamp01(outerMask * (0.28f + 0.78f * shoulderRidge + 0.52f * centerCore));

                    // Longitudinal jet-blasted foam streaks (stretched strongly along V, high frequency across U)
                    float streaksMajor = PeriodicFbm(u * 10f, v, 4, 4, 101);
                    float streaksFine = PeriodicFbm(u * 24f, v, 3, 10, 239);

                    // Lacy frothy cellular breakup (isotropic fine sea-foam texture)
                    float froth = PeriodicFbm(u * 18f, v, 3, 24, 521);
                    float microBubbles = PeriodicFbm(u * 38f, v, 2, 48, 887);

                    // Combine into continuous streaked aerated whitewater
                    float foamNoise = (streaksMajor * 0.44f) + (streaksFine * 0.26f) + (froth * 0.20f) + (microBubbles * 0.10f);

                    // Contrast shaping: crisp lacy white filaments surrounded by softer mist wash
                    float filaments = SmoothStep(0.32f, 0.78f, foamNoise);
                    float softBase = SmoothStep(0.18f, 0.65f, streaksMajor * 0.65f + froth * 0.35f) * 0.45f;

                    float alpha = Mathf.Clamp01(profile * Mathf.Clamp01(softBase + filaments * 0.88f));

                    // Force absolute zero alpha on extreme outer columns to guarantee zero clamp artifacts
                    if (x <= 1 || x >= width - 2)
                        alpha = 0f;

                    // Slight cool-white aerated foam tint (pure white highlights, faint aqua-white in thin froth)
                    float brightness = Mathf.Lerp(0.88f, 1.0f, filaments);
                    byte r = (byte)Mathf.RoundToInt(brightness * 246f);
                    byte g = (byte)Mathf.RoundToInt(brightness * 252f);
                    byte b = (byte)Mathf.RoundToInt(brightness * 255f);
                    byte a = (byte)Mathf.RoundToInt(alpha * 255f);

                    pixels[y * width + x] = new Color32(r, g, b, a);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(true, false);
            return tex;
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        // Seamless periodic FBM along V (v in [0, 1)) with base periodY integer repeats per tile
        private static float PeriodicFbm(float x, float vNormalized, int octaves, int basePeriodY, int seed)
        {
            float sum = 0f;
            float amp = 0.5f;
            float ampSum = 0f;
            float freqX = 1f;
            int periodY = basePeriodY;

            for (int i = 0; i < octaves; i++)
            {
                sum += PeriodicValueNoise(x * freqX, vNormalized * periodY, periodY, seed + i * 73) * amp;
                ampSum += amp;
                freqX *= 2.02f;
                periodY *= 2;
                amp *= 0.5f;
            }

            return ampSum > 0f ? sum / ampSum : 0f;
        }

        private static float PeriodicValueNoise(float x, float y, int periodY, int seed)
        {
            int x0 = Mathf.FloorToInt(x);
            int y0 = Mathf.FloorToInt(y);
            float fx = x - x0;
            float fy = y - y0;

            float ux = fx * fx * (3f - 2f * fx);
            float uy = fy * fy * (3f - 2f * fy);

            int py0 = ((y0 % periodY) + periodY) % periodY;
            int py1 = (py0 + 1) % periodY;

            float n00 = Hash2D(x0, py0, seed);
            float n10 = Hash2D(x0 + 1, py0, seed);
            float n01 = Hash2D(x0, py1, seed);
            float n11 = Hash2D(x0 + 1, py1, seed);

            float nx0 = Mathf.Lerp(n00, n10, ux);
            float nx1 = Mathf.Lerp(n01, n11, ux);
            return Mathf.Lerp(nx0, nx1, uy);
        }

        private static float Hash2D(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0x00FFFFFFu) / 16777215f;
            }
        }

        private void ResolveTemplatesFromEncyclopedia()
        {
            Encyclopedia enc = null;
            try
            {
                enc = Encyclopedia.i;
            }
            catch
            {
                return;
            }

            if (enc == null)
                return;

            ParticleSystem mistTemplate = null;
            string mistSource = null;

            Material trailSourceMat = null;
            string trailSourceName = null;

            // 1. Prefer native 3D aircraft water-spray mist (DownwashEffect / Downwash)
            if (enc.aircraft != null)
            {
                for (int i = 0; i < enc.aircraft.Count && mistTemplate == null; i++)
                {
                    AircraftDefinition acDef = enc.aircraft[i];
                    if (acDef == null || acDef.unitPrefab == null)
                        continue;

                    DownwashEffect[] dwEffects = acDef.unitPrefab.GetComponentsInChildren<DownwashEffect>(true);
                    if (dwEffects != null && DownwashEffectWaterField != null)
                    {
                        for (int j = 0; j < dwEffects.Length && mistTemplate == null; j++)
                        {
                            ParticleSystem[] waterFx = DownwashEffectWaterField.GetValue(dwEffects[j]) as ParticleSystem[];
                            if (waterFx == null)
                                continue;

                            mistTemplate = PickBestBillboardSystem(waterFx);
                            if (mistTemplate != null)
                                mistSource = $"DownwashEffect ({acDef.unitName})";
                        }
                    }
                }

                for (int i = 0; i < enc.aircraft.Count && mistTemplate == null; i++)
                {
                    AircraftDefinition acDef = enc.aircraft[i];
                    if (acDef == null || acDef.unitPrefab == null)
                        continue;

                    Downwash[] downwashes = acDef.unitPrefab.GetComponentsInChildren<Downwash>(true);
                    if (downwashes != null && DownwashWaterTransformField != null)
                    {
                        for (int j = 0; j < downwashes.Length && mistTemplate == null; j++)
                        {
                            Transform sprayTransform = DownwashWaterTransformField.GetValue(downwashes[j]) as Transform;
                            if (sprayTransform == null)
                                continue;

                            ParticleSystem[] waterFx = sprayTransform.GetComponentsInChildren<ParticleSystem>(true);
                            mistTemplate = PickBestBillboardSystem(waterFx);
                            if (mistTemplate != null)
                                mistSource = $"Downwash ({acDef.unitName})";
                        }
                    }
                }
            }

            // 2. Borrow URP water-particle shader/material from Ship.wakeParticles for our continuous ribbon
            //    (and fallback mist template if needed)
            if (enc.ships != null && ShipWakeParticlesField != null && WakeSystemField != null)
            {
                ParticleSystem fallbackShipBillboard = null;
                string fallbackShipBillboardSource = null;
                ParticleSystem fallbackAnyShipSystem = null;
                string fallbackAnyShipSource = null;

                for (int i = 0; i < enc.ships.Count; i++)
                {
                    ShipDefinition shipDef = enc.ships[i];
                    if (shipDef == null || shipDef.unitPrefab == null)
                        continue;

                    Ship shipComp = shipDef.unitPrefab.GetComponent<Ship>();
                    if (shipComp == null)
                        continue;

                    Array wakeArray = ShipWakeParticlesField.GetValue(shipComp) as Array;
                    if (wakeArray == null || wakeArray.Length == 0)
                        continue;

                    for (int j = 0; j < wakeArray.Length; j++)
                    {
                        object wakeObj = wakeArray.GetValue(j);
                        if (wakeObj == null)
                            continue;

                        ParticleSystem ps = WakeSystemField.GetValue(wakeObj) as ParticleSystem;
                        if (ps == null)
                            continue;

                        ParticleSystemRenderer renderer = ps.GetComponent<ParticleSystemRenderer>();
                        if (renderer == null || renderer.sharedMaterial == null)
                            continue;

                        if (trailSourceMat == null)
                        {
                            trailSourceMat = renderer.sharedMaterial;
                            trailSourceName = $"ShipWake ({shipDef.unitName})";
                        }

                        if (fallbackAnyShipSystem == null)
                        {
                            fallbackAnyShipSystem = ps;
                            fallbackAnyShipSource = $"Ship ({shipDef.unitName})";
                        }

                        if (fallbackShipBillboard == null && renderer.renderMode == ParticleSystemRenderMode.Billboard)
                        {
                            fallbackShipBillboard = ps;
                            fallbackShipBillboardSource = $"ShipSpray ({shipDef.unitName})";
                        }
                    }
                }

                if (mistTemplate == null)
                {
                    mistTemplate = fallbackShipBillboard != null ? fallbackShipBillboard : fallbackAnyShipSystem;
                    mistSource = fallbackShipBillboard != null ? fallbackShipBillboardSource : fallbackAnyShipSource;
                }
            }

            if (trailSourceMat == null && mistTemplate != null)
            {
                ParticleSystemRenderer r = mistTemplate.GetComponent<ParticleSystemRenderer>();
                if (r != null && r.sharedMaterial != null)
                {
                    trailSourceMat = r.sharedMaterial;
                    trailSourceName = mistSource;
                }
            }

            if (mistTemplate != null || trailSourceMat != null)
            {
                _templates = new SprayTemplateSet
                {
                    MistTemplate = mistTemplate,
                    SurfaceTrailSourceMaterial = trailSourceMat,
                    MistSourceName = mistSource ?? "None",
                    TrailMaterialSourceName = trailSourceName ?? "FallbackURP"
                };

                Logger.LogInfo($"Jet water spray templates ready: mist='{_templates.MistSourceName}', surfaceTrailShaderFrom='{_templates.TrailMaterialSourceName}'.");
            }
        }

        private static ParticleSystem PickBestBillboardSystem(ParticleSystem[] systems)
        {
            if (systems == null || systems.Length == 0)
                return null;

            ParticleSystem fallback = null;
            for (int i = 0; i < systems.Length; i++)
            {
                ParticleSystem ps = systems[i];
                if (ps == null)
                    continue;

                ParticleSystemRenderer renderer = ps.GetComponent<ParticleSystemRenderer>();
                if (renderer == null || renderer.sharedMaterial == null)
                    continue;

                if (fallback == null)
                    fallback = ps;

                if (renderer.renderMode == ParticleSystemRenderMode.Billboard)
                    return ps;
            }

            return fallback;
        }

        private static void AircraftAwakePostfix(Aircraft __instance)
        {
            if (__instance == null)
                return;

            AircraftWaterSprayController controller = __instance.GetComponent<AircraftWaterSprayController>();
            if (controller == null)
            {
                controller = __instance.gameObject.AddComponent<AircraftWaterSprayController>();
            }
            controller.Bind(__instance);
        }
    }

    /// <summary>
    /// Continuous FloatingOrigin-safe procedural mesh ribbon lying flat on top of the water surface.
    /// Eliminates discrete oval particle stamps by generating a seamless, expanding, feathered wake ribbon
    /// in Datum.origin local space.
    /// </summary>
    internal sealed class WaterSurfaceTrailRibbon : MonoBehaviour
    {
        private const int MaxSlices = 300;
        private const int VertsPerSlice = 13;
        private const float MinSliceSpacing = 2.2f;
        private const float MaxTurnAngleDeg = 4.5f;
        private const float FoamTileLengthMeters = 34f;
        private const float HeadAlphaFadeFraction = 0.13f;
        private const float MinHeadAlphaFadeMeters = 20f;

        // 13-point cross-section (denser near the nose apex) for a completely smooth, facet-free rounded bow
        private static readonly float[] CrossOffsets =
        {
            -1.00f, -0.82f, -0.64f, -0.46f, -0.28f, -0.12f,
             0.00f,
             0.12f,  0.28f,  0.46f,  0.64f,  0.82f,  1.00f
        };
        private static readonly float[] CrossUVs =
        {
            0.00f, 0.09f, 0.18f, 0.27f, 0.36f, 0.44f,
            0.50f,
            0.56f, 0.64f, 0.73f, 0.82f, 0.91f, 1.00f
        };
        private static readonly float[] CrossAlphaProfile =
        {
            0.00f, 0.58f, 0.92f, 1.00f, 0.96f, 0.92f,
            0.90f,
            0.92f, 0.96f, 1.00f, 0.92f, 0.58f, 0.00f
        };

        private Mesh _mesh;
        private MeshFilter _meshFilter;
        private MeshRenderer _meshRenderer;

        private readonly List<TrailSlice> _slices = new List<TrailSlice>(MaxSlices);
        private readonly List<Vector3> _vertices = new List<Vector3>(MaxSlices * VertsPerSlice);
        private readonly List<Vector3> _normals = new List<Vector3>(MaxSlices * VertsPerSlice);
        private readonly List<Vector2> _uvs = new List<Vector2>(MaxSlices * VertsPerSlice);
        private readonly List<Color32> _colors = new List<Color32>(MaxSlices * VertsPerSlice);
        private readonly List<int> _triangles = new List<int>(MaxSlices * (VertsPerSlice - 1) * 6);

        private bool _segmentOpen;
        private bool _hasLiveHead;
        private float _cumulativeDistance;
        private bool _orphaned;
        private float _lastOpacityScale = 1f;

        public void Initialize(Material material)
        {
            _meshFilter = gameObject.AddComponent<MeshFilter>();
            _meshRenderer = gameObject.AddComponent<MeshRenderer>();

            _mesh = new Mesh();
            _mesh.name = "JetWaterSurfaceTrailMesh";
            _mesh.MarkDynamic();
            _meshFilter.sharedMesh = _mesh;

            _meshRenderer.sharedMaterial = material;
            _meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _meshRenderer.receiveShadows = false;
            _meshRenderer.lightProbeUsage = LightProbeUsage.Off;
            _meshRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _meshRenderer.allowOcclusionWhenDynamic = false;
        }

        public void SetMaterial(Material material)
        {
            if (_meshRenderer != null && material != null)
            {
                _meshRenderer.sharedMaterial = material;
            }
        }

        public void SamplePoint(
            Vector3 worldWaterPos,
            Vector3 worldForward,
            Vector3 worldRight,
            float baseHalfWidth,
            float expandMultiplier,
            float intensity,
            float lifetime,
            float opacityScale)
        {
            _lastOpacityScale = opacityScale;
            Transform parent = transform.parent;
            Vector3 localPos = parent != null ? parent.InverseTransformPoint(worldWaterPos) : worldWaterPos;
            Vector3 localForward = parent != null ? parent.InverseTransformDirection(worldForward) : worldForward;
            localForward.y = 0f;
            float fMag = localForward.magnitude;
            localForward = fMag > 0.0001f ? (localForward / fMag) : Vector3.forward;

            Vector3 localRight = parent != null ? parent.InverseTransformDirection(worldRight) : worldRight;
            localRight.y = 0f;
            float rMag = localRight.magnitude;
            localRight = rMag > 0.0001f ? (localRight / rMag) : Vector3.Cross(Vector3.up, localForward).normalized;

            float now = Time.time;

            if (!_segmentOpen || _slices.Count == 0)
            {
                AppendSlice(new TrailSlice
                {
                    CenterLocal = localPos,
                    ForwardLocal = localForward,
                    RightLocal = localRight,
                    BirthTime = now,
                    Lifetime = lifetime,
                    BaseHalfWidth = baseHalfWidth,
                    ExpandMultiplier = expandMultiplier,
                    Intensity = intensity,
                    DistanceV = _cumulativeDistance / FoamTileLengthMeters,
                    StartsNewSegment = true
                });

                AppendSlice(new TrailSlice
                {
                    CenterLocal = localPos,
                    ForwardLocal = localForward,
                    RightLocal = localRight,
                    BirthTime = now,
                    Lifetime = lifetime,
                    BaseHalfWidth = baseHalfWidth,
                    ExpandMultiplier = expandMultiplier,
                    Intensity = intensity,
                    DistanceV = _cumulativeDistance / FoamTileLengthMeters,
                    StartsNewSegment = false
                });

                _segmentOpen = true;
                _hasLiveHead = true;
                return;
            }

            int anchorIdx = _hasLiveHead && _slices.Count >= 2 ? _slices.Count - 2 : _slices.Count - 1;
            TrailSlice anchor = _slices[anchorIdx];
            Vector3 delta = localPos - anchor.CenterLocal;
            delta.y = 0f;
            float dist = delta.magnitude;

            if (dist > 140f)
            {
                EndSegment();
                SamplePoint(worldWaterPos, worldForward, worldRight, baseHalfWidth, expandMultiplier, intensity, lifetime, opacityScale);
                return;
            }

            float angle = Vector3.Angle(anchor.RightLocal, localRight);

            if (dist >= MinSliceSpacing || (dist >= 1.2f && angle >= MaxTurnAngleDeg))
            {
                _cumulativeDistance += dist;

                TrailSlice committed = new TrailSlice
                {
                    CenterLocal = localPos,
                    ForwardLocal = localForward,
                    RightLocal = localRight,
                    BirthTime = now,
                    Lifetime = lifetime,
                    BaseHalfWidth = baseHalfWidth,
                    ExpandMultiplier = expandMultiplier,
                    Intensity = intensity,
                    DistanceV = _cumulativeDistance / FoamTileLengthMeters,
                    StartsNewSegment = false
                };

                if (_hasLiveHead && _slices.Count >= 1)
                {
                    _slices[_slices.Count - 1] = committed;
                }
                else
                {
                    AppendSlice(committed);
                }

                AppendSlice(committed);
                _hasLiveHead = true;
            }
            else if (_hasLiveHead && _slices.Count >= 1)
            {
                float liveDist = _cumulativeDistance + dist;
                _slices[_slices.Count - 1] = new TrailSlice
                {
                    CenterLocal = localPos,
                    ForwardLocal = localForward,
                    RightLocal = localRight,
                    BirthTime = now,
                    Lifetime = lifetime,
                    BaseHalfWidth = baseHalfWidth,
                    ExpandMultiplier = expandMultiplier,
                    Intensity = intensity,
                    DistanceV = liveDist / FoamTileLengthMeters,
                    StartsNewSegment = false
                };
            }
        }

        public void EndSegment()
        {
            _segmentOpen = false;
            _hasLiveHead = false;
        }

        public void MarkOrphaned()
        {
            _orphaned = true;
            EndSegment();
        }

        public void TickAndRebuildMesh(float opacityScale)
        {
            _lastOpacityScale = opacityScale;
            RebuildMeshInternal();
        }

        private void LateUpdate()
        {
            if (!_orphaned)
                return;

            RebuildMeshInternal();
            if (_slices.Count == 0)
            {
                Destroy(gameObject);
            }
        }

        private void AppendSlice(TrailSlice slice)
        {
            if (_slices.Count >= MaxSlices)
            {
                _slices.RemoveAt(0);
                if (_slices.Count > 0)
                {
                    TrailSlice first = _slices[0];
                    first.StartsNewSegment = true;
                    _slices[0] = first;
                }
            }
            _slices.Add(slice);
        }

        private void RebuildMeshInternal()
        {
            if (_mesh == null)
                return;

            float now = Time.time;

            int removeCount = 0;
            while (removeCount < _slices.Count)
            {
                TrailSlice s = _slices[removeCount];
                if (now - s.BirthTime >= s.Lifetime)
                {
                    removeCount++;
                }
                else
                {
                    break;
                }
            }

            if (removeCount > 0)
            {
                _slices.RemoveRange(0, removeCount);
                if (_slices.Count > 0)
                {
                    TrailSlice first = _slices[0];
                    first.StartsNewSegment = true;
                    _slices[0] = first;
                }
                else
                {
                    _segmentOpen = false;
                    _hasLiveHead = false;
                }
            }

            if (_slices.Count < 2)
            {
                if (_mesh.vertexCount > 0)
                    _mesh.Clear();
                if (_meshRenderer != null)
                    _meshRenderer.enabled = false;
                return;
            }

            float lightLevel = ComputeSurfaceLightFactor();
            byte rgb = (byte)Mathf.RoundToInt(lightLevel * 255f);

            _vertices.Clear();
            _normals.Clear();
            _uvs.Clear();
            _colors.Clear();
            _triangles.Clear();

            Vector3 minB = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 maxB = new Vector3(float.MinValue, float.MinValue, float.MinValue);

            int sliceCount = _slices.Count;

            for (int i = 0; i < sliceCount; i++)
            {
                TrailSlice s = _slices[i];
                float ageNorm = Mathf.Clamp01((now - s.BirthTime) / Mathf.Max(0.1f, s.Lifetime));

                // Turbulent lateral spreading across the water as the jet wash ages
                float baseExpandedHalfW = s.BaseHalfWidth * (1f + Mathf.Pow(ageNorm, 0.72f) * s.ExpandMultiplier);

                // Compute distance forward to this segment's leading tip (directly under the aircraft)
                // so we can sculpt a smooth, corner-free rounded U/V bow at the front of the trail.
                float headVLength = Mathf.Max(28f, s.BaseHalfWidth * 2.5f);
                bool isSegmentHead = (i == sliceCount - 1) || _slices[i + 1].StartsNewSegment;
                float distToHead = 0f;
                bool nearSegmentHead = false;

                if (isSegmentHead)
                {
                    distToHead = 0f;
                    nearSegmentHead = true;
                }
                else
                {
                    int k = i;
                    while (k < sliceCount - 1 && !_slices[k + 1].StartsNewSegment && distToHead < headVLength)
                    {
                        distToHead += (_slices[k + 1].CenterLocal - _slices[k].CenterLocal).magnitude;
                        k++;
                    }
                    if (k == sliceCount - 1 || _slices[k + 1].StartsNewSegment)
                    {
                        nearSegmentHead = distToHead < headVLength;
                    }
                }

                // Gentle C1-continuous width ease along the bow (no narrow pointed pinch or corner kinks)
                float vZoneNorm = nearSegmentHead ? Mathf.Clamp01(distToHead / headVLength) : 1f;
                float smoothVZone = vZoneNorm * vZoneNorm * (3f - 2f * vZoneNorm);
                float roundedVTaper = Mathf.Lerp(0.62f, 1.0f, smoothVZone);
                float halfW = baseExpandedHalfW * roundedVTaper;

                // Sweep outer edges aft along a smooth semi-elliptical/parabolic curve near the leading edge
                // (S/L <= 0.52 guarantees zero folded/self-intersecting triangles)
                float frontWeight = 1f - smoothVZone;
                float maxSweepBack = Mathf.Min(s.BaseHalfWidth * 1.15f, headVLength * 0.52f);

                // Smooth fade out along the tail & soft wind-blown ease-in over the first ~13% of the trail
                // (also at least MinHeadAlphaFadeMeters from the front tip so the leading bow never has a hard border)
                float tailFade = Mathf.Pow(1f - ageNorm, 1.35f);

                float ageHeadT = Mathf.Clamp01(ageNorm / HeadAlphaFadeFraction);
                float distHeadT = nearSegmentHead ? Mathf.Clamp01(distToHead / MinHeadAlphaFadeMeters) : 1f;
                float rawHeadT = Mathf.Min(ageHeadT, distHeadT);
                // Smooth C1 ease-in with gentle start so the foam whispers out of the ocean surface
                float smoothHead = rawHeadT * rawHeadT * (3f - 2f * rawHeadT);
                float headFade = smoothHead * Mathf.Sqrt(smoothHead);

                float startFade = s.StartsNewSegment ? 0f : 1f;

                float sliceAlpha = Mathf.Clamp01(s.Intensity * tailFade * headFade * startFade * _lastOpacityScale);

                // Subtle organic lateral wave undulation as the wake ages (suppressed across the smooth bow)
                float wobble = Mathf.Sin(s.DistanceV * 5.2f + ageNorm * 2.5f) * (halfW * 0.08f * ageNorm * smoothVZone);

                for (int c = 0; c < VertsPerSlice; c++)
                {
                    float offset = CrossOffsets[c];
                    float absOff = Mathf.Abs(offset);
                    float lateral = offset * halfW + wobble * (1f - absOff * 0.35f);

                    // True C-infinity rounded bow: zero slope at center apex (completely round nose, no point),
                    // sweeping smoothly back into the outer flanks with zero sharp angles
                    float sq = absOff * absOff;
                    float ellipseArc = 1f - Mathf.Sqrt(Mathf.Max(0f, 1f - sq));
                    float bowCurve = 0.55f * sq + 0.45f * ellipseArc;
                    float sweepBack = frontWeight * maxSweepBack * bowCurve;

                    Vector3 pos = s.CenterLocal + s.RightLocal * lateral - s.ForwardLocal * sweepBack;

                    _vertices.Add(pos);
                    _normals.Add(Vector3.up);
                    _uvs.Add(new Vector2(CrossUVs[c], s.DistanceV - (sweepBack / FoamTileLengthMeters)));

                    byte a = (byte)Mathf.RoundToInt(Mathf.Clamp01(sliceAlpha * CrossAlphaProfile[c]) * 255f);
                    _colors.Add(new Color32(rgb, rgb, rgb, a));

                    if (pos.x < minB.x) minB.x = pos.x;
                    if (pos.y < minB.y) minB.y = pos.y;
                    if (pos.z < minB.z) minB.z = pos.z;
                    if (pos.x > maxB.x) maxB.x = pos.x;
                    if (pos.y > maxB.y) maxB.y = pos.y;
                    if (pos.z > maxB.z) maxB.z = pos.z;
                }

                if (i > 0 && !s.StartsNewSegment)
                {
                    int prevBase = (i - 1) * VertsPerSlice;
                    int currBase = i * VertsPerSlice;
                    for (int c = 0; c < VertsPerSlice - 1; c++)
                    {
                        int p0 = prevBase + c;
                        int p1 = prevBase + c + 1;
                        int c0 = currBase + c;
                        int c1 = currBase + c + 1;

                        _triangles.Add(p0);
                        _triangles.Add(c0);
                        _triangles.Add(p1);

                        _triangles.Add(p1);
                        _triangles.Add(c0);
                        _triangles.Add(c1);
                    }
                }
            }

            if (_triangles.Count == 0)
            {
                if (_mesh.vertexCount > 0)
                    _mesh.Clear();
                if (_meshRenderer != null)
                    _meshRenderer.enabled = false;
                return;
            }

            _mesh.Clear();
            _mesh.SetVertices(_vertices);
            _mesh.SetNormals(_normals);
            _mesh.SetUVs(0, _uvs);
            _mesh.SetColors(_colors);
            _mesh.SetTriangles(_triangles, 0, false);

            Vector3 boundsCenter = (minB + maxB) * 0.5f;
            Vector3 boundsSize = (maxB - minB) + new Vector3(10f, 6f, 10f);
            _mesh.bounds = new Bounds(boundsCenter, boundsSize);

            if (_meshRenderer != null)
                _meshRenderer.enabled = true;
        }

        private static float ComputeSurfaceLightFactor()
        {
            float ambient = RenderSettings.ambientLight.grayscale;
            float sun = 0f;
            Light sunLight = RenderSettings.sun;
            if (sunLight != null && sunLight.enabled)
            {
                float sunElev = Mathf.Clamp01(-sunLight.transform.forward.y * 2.5f);
                sun = sunLight.intensity * sunElev * 0.7f;
            }
            return Mathf.Clamp(ambient * 1.15f + sun, 0.22f, 1.0f);
        }

        private void OnDestroy()
        {
            if (_mesh != null)
            {
                Destroy(_mesh);
                _mesh = null;
            }
        }
    }

    internal sealed class AircraftWaterSprayController : MonoBehaviour
    {
        private Aircraft _aircraft;
        private GameObject _emitterRoot;
        private JetSprayEmitter _exhaustEmitter;
        private JetSprayEmitter _leftVortexEmitter;
        private JetSprayEmitter _rightVortexEmitter;
        private WaterSurfaceTrailRibbon _surfaceTrailRibbon;

        private bool _emittersInitialized;
        private bool _anyMistPlaying;
        private float _nextSetupAttemptTime;
        private float _nextSurfaceCheckTime;
        private bool _lastCenterOpenWater;
        private bool _lastLeftOpenWater;
        private bool _lastRightOpenWater;
        private float _lastMaxLifetime = 4f;

        private float _aircraftWidth = 14f;
        private float _aircraftLength = 15f;

        public void Bind(Aircraft aircraft)
        {
            _aircraft = aircraft;
            CacheAircraftDimensions();
        }

        private void CacheAircraftDimensions()
        {
            if (_aircraft == null || _aircraft.definition == null)
                return;

            if (_aircraft.definition.width > 1f)
                _aircraftWidth = _aircraft.definition.width;
            if (_aircraft.definition.length > 1f)
                _aircraftLength = _aircraft.definition.length;
        }

        private void LateUpdate()
        {
            AircraftWaterSprayPlugin plugin = AircraftWaterSprayPlugin.Instance;
            if (plugin == null || _aircraft == null)
                return;

            float surfaceOpacity = plugin.SurfaceTrailOpacity;

            if (!plugin.IsActive || !GameManager.ShowEffects || _aircraft.disabled || _aircraft.rb == null)
            {
                StopAllEffects(surfaceOpacity);
                return;
            }

            if (plugin.PlayerOnly && !GameManager.IsLocalAircraft(_aircraft))
            {
                StopAllEffects(surfaceOpacity);
                return;
            }

            if (_aircraft.displayDetail < 0.25f)
            {
                StopAllEffects(surfaceOpacity);
                return;
            }

            Vector3 velocity = _aircraft.rb.linearVelocity;
            Vector3 horizVel = new Vector3(velocity.x, 0f, velocity.z);
            float horizSpeed = horizVel.magnitude;
            float minSpeed = plugin.MinSpeed;

            if (horizSpeed < minSpeed)
            {
                StopAllEffects(surfaceOpacity);
                return;
            }

            Vector3 aircraftPos = _aircraft.transform.position;
            float maxAlt = plugin.MaxAltitude;
            float centerAlt = SafeHeightAboveWater(aircraftPos, maxAlt + 15f);

            float halfSpan = _aircraftWidth * 0.44f;
            if (centerAlt > maxAlt + halfSpan || centerAlt < -2f)
            {
                StopAllEffects(surfaceOpacity);
                return;
            }

            Vector3 horizDir = horizVel / horizSpeed;
            Vector3 horizRight = Vector3.Cross(Vector3.up, horizDir).normalized;

            Vector3 wingRight3D = _aircraft.transform.right;
            Vector3 leftWingWorld = aircraftPos - wingRight3D * halfSpan;
            Vector3 rightWingWorld = aircraftPos + wingRight3D * halfSpan;

            float leftAlt = SafeHeightAboveWater(leftWingWorld, maxAlt + 10f);
            float rightAlt = SafeHeightAboveWater(rightWingWorld, maxAlt + 10f);

            if (centerAlt > maxAlt && leftAlt > maxAlt && rightAlt > maxAlt)
            {
                StopAllEffects(surfaceOpacity);
                return;
            }

            float trailSlope = plugin.AltitudeTrailSlope;
            float behindBase = (_aircraftLength * 0.55f) + plugin.BehindOffset;

            Vector3 centerProbe = aircraftPos - horizDir * (behindBase + Mathf.Max(0f, centerAlt) * trailSlope);
            Vector3 centerWater = SafePositionOnWater(centerProbe);

            Vector3 leftProbe = leftWingWorld - horizDir * (behindBase * 0.85f + Mathf.Max(0f, leftAlt) * (trailSlope * 0.9f));
            Vector3 leftWater = SafePositionOnWater(leftProbe);

            Vector3 rightProbe = rightWingWorld - horizDir * (behindBase * 0.85f + Mathf.Max(0f, rightAlt) * (trailSlope * 0.9f));
            Vector3 rightWater = SafePositionOnWater(rightProbe);

            if (Time.unscaledTime >= _nextSurfaceCheckTime)
            {
                _nextSurfaceCheckTime = Time.unscaledTime + 0.05f;
                _lastCenterOpenWater = centerAlt <= maxAlt && centerAlt >= -1.5f && IsOpenWaterColumn(aircraftPos, centerWater);
                _lastLeftOpenWater = leftAlt <= maxAlt && leftAlt >= -1.5f && IsOpenWaterColumn(leftWingWorld, leftWater);
                _lastRightOpenWater = rightAlt <= maxAlt && rightAlt >= -1.5f && IsOpenWaterColumn(rightWingWorld, rightWater);
            }

            if (!_lastCenterOpenWater && !_lastLeftOpenWater && !_lastRightOpenWater)
            {
                StopAllEffects(surfaceOpacity);
                return;
            }

            if (!_emittersInitialized)
            {
                if (Time.unscaledTime < _nextSetupAttemptTime)
                    return;

                _nextSetupAttemptTime = Time.unscaledTime + 0.5f;
                if (!TryInitializeEffects(plugin))
                    return;
            }

            if (_emitterRoot == null)
            {
                _emittersInitialized = false;
                return;
            }

            // Keep parented to Datum.origin so floating-origin shifts move all active mist & surface ribbon seamlessly
            Transform datumOrigin = Datum.origin;
            if (datumOrigin != null && _emitterRoot.transform.parent != datumOrigin)
            {
                _emitterRoot.transform.SetParent(datumOrigin, true);
                RebindCustomSimSpace(datumOrigin);
            }
            if (datumOrigin != null && _surfaceTrailRibbon != null && _surfaceTrailRibbon.transform.parent != datumOrigin)
            {
                _surfaceTrailRibbon.transform.SetParent(datumOrigin, false);
                _surfaceTrailRibbon.transform.localPosition = Vector3.zero;
                _surfaceTrailRibbon.transform.localRotation = Quaternion.identity;
                _surfaceTrailRibbon.transform.localScale = Vector3.one;
            }

            float throttle = 0.7f;
            try
            {
                ControlInputs inputs = _aircraft.GetInputs();
                if (inputs != null)
                    throttle = Mathf.Clamp01(inputs.throttle);
            }
            catch
            {
                // Fallback to cruise throttle if inputs unavailable.
            }

            float fullSpeed = plugin.FullIntensitySpeed;
            float speedNorm = Mathf.Clamp01((horizSpeed - minSpeed) / Mathf.Max(1f, fullSpeed - minSpeed));
            float speedIntensity = Mathf.Lerp(0.22f, 1.0f, Mathf.Pow(speedNorm, 0.85f));
            float throttleBoost = Mathf.Lerp(0.65f, 1.35f, throttle);

            float sizeFactor = Mathf.Clamp(_aircraftWidth / 14f, 0.65f, 2.0f) * plugin.SprayScale;
            float heightFactor = plugin.SprayHeight;
            float densityFactor = plugin.SprayDensity;
            float opacityFactor = plugin.SprayOpacity;
            float lifeFactor = plugin.SprayLifetimeMultiplier;
            int maxParticles = plugin.MaxParticlesPerSystem;

            Quaternion levelHeadingRot = Quaternion.LookRotation(horizDir, Vector3.up);
            _emitterRoot.transform.SetPositionAndRotation(
                new Vector3(centerWater.x, centerWater.y + 0.15f, centerWater.z),
                levelHeadingRot
            );

            Vector3 jetMistDrift = Vector3.ClampMagnitude(horizVel * 0.10f, 18f);

            bool anyMistActive = false;
            float maxLife = 3.5f;

            // 1. Continuous Procedural Water-Surface Ribbon Trail (starts with a rounded V-bow directly under the aircraft!)
            float centerAltIntensity = ComputeAltitudeIntensity(centerAlt, maxAlt);
            float trailIntensity = _lastCenterOpenWater && plugin.EnableSurfaceTrail
                ? Mathf.Clamp01(centerAltIntensity * speedIntensity * Mathf.Lerp(0.80f, 1.20f, throttle))
                : 0f;

            if (_surfaceTrailRibbon != null)
            {
                if (trailIntensity > 0.02f)
                {
                    // Anchor the rounded V-bow directly under the aircraft (drifting only slightly aft at higher altitudes)
                    float noseLag = Mathf.Max(0f, centerAlt - 5f) * (trailSlope * 0.25f);
                    Vector3 underAircraftProbe = aircraftPos - horizDir * noseLag;
                    Vector3 underAircraftWater = SafePositionOnWater(underAircraftProbe);
                    Vector3 ribbonWaterPos = new Vector3(underAircraftWater.x, underAircraftWater.y + 0.14f, underAircraftWater.z);

                    float baseHalfWidth = Mathf.Clamp(_aircraftWidth * 0.56f, 5.0f, 24f)
                        * Mathf.Lerp(0.65f, 1.18f, trailIntensity)
                        * plugin.SurfaceTrailWidth;
                    float expandMult = Mathf.Lerp(0.85f, 1.45f, trailIntensity);
                    float trailLife = plugin.SurfaceTrailLifetime * Mathf.Lerp(0.65f, 1.15f, trailIntensity);

                    _surfaceTrailRibbon.SamplePoint(
                        ribbonWaterPos,
                        horizDir,
                        horizRight,
                        baseHalfWidth,
                        expandMult,
                        Mathf.Clamp01(trailIntensity * 0.90f),
                        trailLife,
                        surfaceOpacity
                    );
                }
                else
                {
                    _surfaceTrailRibbon.EndSegment();
                }

                _surfaceTrailRibbon.TickAndRebuildMesh(surfaceOpacity);
            }

            // 2. Center Exhaust Jet-Blast Rooster-Tail Mist Plume
            //    Rises dramatically higher the closer the aircraft skims the water — towering above aircraft altitude at very low passes!
            float exhaustIntensity = _lastCenterOpenWater && plugin.EnableExhaustPlume
                ? Mathf.Clamp01(centerAltIntensity * speedIntensity * throttleBoost)
                : 0f;

            if (_exhaustEmitter != null && _exhaustEmitter.System != null)
            {
                if (exhaustIntensity > 0.02f)
                {
                    float lowSkimBoost = ComputeUltraLowBoost(centerAlt, maxAlt);
                    // Target plume peak height: modest (~3-8m) when high, towering (22-38m+, well above the aircraft!) when skimming very low
                    float targetPeakHeight = (Mathf.Lerp(3.0f, 13.0f, centerAltIntensity) + (lowSkimBoost * 26.0f))
                        * speedIntensity * Mathf.Lerp(0.8f, 1.25f, throttle) * heightFactor;

                    // Steeper upward launch angle as the jet gets lower so the rooster tail rockets above the aircraft's altitude
                    float upWeight = Mathf.Lerp(0.62f, 1.45f, Mathf.Clamp01(centerAltIntensity * 0.5f + lowSkimBoost * 0.85f));
                    Vector3 blastDir = Vector3.Normalize(Vector3.up * upWeight - horizDir * 0.58f);

                    _exhaustEmitter.Transform.SetPositionAndRotation(
                        new Vector3(centerWater.x, centerWater.y + 0.35f, centerWater.z),
                        Quaternion.LookRotation(blastDir, Vector3.up)
                    );

                    // Vertical kinematics with gravityModifier = 0.55 (g_eff ~ 5.4 m/s^2) and gentle air drag
                    float requiredUpVel = Mathf.Sqrt(2f * 5.4f * Mathf.Max(2f, targetPeakHeight)) * 1.32f;
                    float blastSpeed = Mathf.Clamp(requiredUpVel / Mathf.Max(0.45f, blastDir.y), 10f, 62f);

                    float startSize = Mathf.Lerp(2.8f, 8.2f, Mathf.Clamp01(exhaustIntensity + lowSkimBoost * 0.35f)) * sizeFactor;
                    float life = (Mathf.Lerp(1.5f, 3.1f, exhaustIntensity) + lowSkimBoost * 1.35f) * lifeFactor;
                    float spacing = Mathf.Max(2.0f, startSize * 0.40f);
                    float rate = Mathf.Clamp((horizSpeed / spacing) * Mathf.Lerp(0.45f, 1.25f, exhaustIntensity) * densityFactor, 8f, 180f);
                    float alpha = Mathf.Clamp01(Mathf.Lerp(0.22f, 0.78f, exhaustIntensity) * opacityFactor);

                    ApplyEmitterParams(_exhaustEmitter, startSize, blastSpeed, life, rate, alpha, jetMistDrift, maxParticles);
                    _exhaustEmitter.Shape.radius = Mathf.Clamp(_aircraftWidth * 0.16f * plugin.SprayScale, 0.8f, 4.5f);
                    _exhaustEmitter.LimitVelocity.limit = Mathf.Lerp(6f, 24f, Mathf.Clamp01(centerAltIntensity * 0.4f + lowSkimBoost * 0.8f)) * heightFactor;

                    if (!_exhaustEmitter.System.isPlaying)
                        _exhaustEmitter.System.Play(true);

                    anyMistActive = true;
                    if (life > maxLife) maxLife = life;
                }
                else
                {
                    StopEmitter(_exhaustEmitter);
                }
            }

            // 3. Bank-Aware Twin Wingtip-Vortex Spray Curtains
            UpdateWingtipEmitter(
                _leftVortexEmitter,
                -1f,
                leftWater,
                leftAlt,
                maxAlt,
                _lastLeftOpenWater && plugin.EnableWingtipVortices,
                horizDir,
                horizRight,
                horizSpeed,
                speedIntensity,
                sizeFactor,
                heightFactor,
                densityFactor,
                opacityFactor,
                lifeFactor,
                jetMistDrift,
                maxParticles,
                ref anyMistActive,
                ref maxLife
            );

            UpdateWingtipEmitter(
                _rightVortexEmitter,
                1f,
                rightWater,
                rightAlt,
                maxAlt,
                _lastRightOpenWater && plugin.EnableWingtipVortices,
                horizDir,
                horizRight,
                horizSpeed,
                speedIntensity,
                sizeFactor,
                heightFactor,
                densityFactor,
                opacityFactor,
                lifeFactor,
                jetMistDrift,
                maxParticles,
                ref anyMistActive,
                ref maxLife
            );

            _lastMaxLifetime = maxLife;
            _anyMistPlaying = anyMistActive;
        }

        private void UpdateWingtipEmitter(
            JetSprayEmitter emitter,
            float sideSign,
            Vector3 wingWaterPos,
            float wingAlt,
            float maxAlt,
            bool allowed,
            Vector3 horizDir,
            Vector3 horizRight,
            float horizSpeed,
            float speedIntensity,
            float sizeFactor,
            float heightFactor,
            float densityFactor,
            float opacityFactor,
            float lifeFactor,
            Vector3 jetMistDrift,
            int maxParticles,
            ref bool anyActive,
            ref float maxLife)
        {
            if (emitter == null || emitter.System == null)
                return;

            float altIntensity = allowed ? ComputeAltitudeIntensity(wingAlt, maxAlt) : 0f;
            float vortexIntensity = Mathf.Clamp01(altIntensity * speedIntensity);

            if (vortexIntensity <= 0.02f)
            {
                StopEmitter(emitter);
                return;
            }

            float lowSkimBoost = ComputeUltraLowBoost(wingAlt, maxAlt);
            float targetPeakHeight = (Mathf.Lerp(2.5f, 11.0f, altIntensity) + (lowSkimBoost * 22.0f))
                * speedIntensity * heightFactor;

            float upWeight = Mathf.Lerp(0.50f, 1.32f, Mathf.Clamp01(altIntensity * 0.45f + lowSkimBoost * 0.85f));
            Vector3 curlDir = Vector3.Normalize(
                (horizRight * (sideSign * 0.74f))
                + (Vector3.up * upWeight)
                - (horizDir * 0.32f)
            );

            emitter.Transform.SetPositionAndRotation(
                new Vector3(wingWaterPos.x, wingWaterPos.y + 0.30f, wingWaterPos.z),
                Quaternion.LookRotation(curlDir, Vector3.up)
            );

            // Vertical kinematics with gravityModifier = 0.35 (g_eff ~ 3.43 m/s^2) and light drag
            float requiredUpVel = Mathf.Sqrt(2f * 3.43f * Mathf.Max(2f, targetPeakHeight)) * 1.28f;
            float curlSpeed = Mathf.Clamp(requiredUpVel / Mathf.Max(0.40f, curlDir.y), 8f, 52f);

            float startSize = Mathf.Lerp(2.4f, 7.0f, Mathf.Clamp01(vortexIntensity + lowSkimBoost * 0.3f)) * sizeFactor;
            float life = (Mathf.Lerp(1.5f, 3.4f, vortexIntensity) + lowSkimBoost * 1.2f) * lifeFactor;
            float spacing = Mathf.Max(2.2f, startSize * 0.46f);
            float rate = Mathf.Clamp((horizSpeed / spacing) * Mathf.Lerp(0.35f, 1.0f, vortexIntensity) * densityFactor, 5f, 125f);
            float alpha = Mathf.Clamp01(Mathf.Lerp(0.18f, 0.64f, vortexIntensity) * opacityFactor);

            ApplyEmitterParams(emitter, startSize, curlSpeed, life, rate, alpha, jetMistDrift, maxParticles);
            emitter.Shape.radius = Mathf.Clamp(_aircraftWidth * 0.12f * sizeFactor, 0.6f, 3.5f);
            emitter.LimitVelocity.limit = Mathf.Lerp(5f, 20f, Mathf.Clamp01(altIntensity * 0.4f + lowSkimBoost * 0.8f)) * heightFactor;

            if (!emitter.System.isPlaying)
                emitter.System.Play(true);

            anyActive = true;
            if (life > maxLife)
                maxLife = life;
        }

        private static float ComputeAltitudeIntensity(float altAboveWater, float maxAlt)
        {
            if (altAboveWater > maxAlt || altAboveWater < -1.5f)
                return 0f;

            float norm = Mathf.Clamp01(1f - (Mathf.Max(0f, altAboveWater) / maxAlt));
            return Mathf.Pow(norm, 1.35f);
        }

        private static float ComputeUltraLowBoost(float altAboveWater, float maxAlt)
        {
            float skimCeiling = Mathf.Min(maxAlt, 26f);
            if (altAboveWater >= skimCeiling || altAboveWater < -1.5f)
                return 0f;

            float norm = Mathf.Clamp01(1f - (Mathf.Max(0f, altAboveWater) / skimCeiling));
            return Mathf.Pow(norm, 1.45f);
        }

        private static void ApplyEmitterParams(
            JetSprayEmitter emitter,
            float startSize,
            float startSpeed,
            float life,
            float rate,
            float alpha,
            Vector3 driftVelocity,
            int maxParticles)
        {
            emitter.Main.maxParticles = Mathf.Max(emitter.Main.maxParticles, maxParticles);
            emitter.Main.startSize = new ParticleSystem.MinMaxCurve(startSize * 0.72f, startSize * 1.28f);
            emitter.Main.startSpeed = new ParticleSystem.MinMaxCurve(startSpeed * 0.7f, startSpeed * 1.3f);
            emitter.Main.startLifetime = new ParticleSystem.MinMaxCurve(life * 0.75f, life * 1.25f);
            emitter.Main.emitterVelocity = driftVelocity;

            Color c = emitter.BaseColor;
            c.a = alpha;
            emitter.Main.startColor = c;

            emitter.Emission.rateOverTime = rate;
        }

        private static float SafeHeightAboveWater(Vector3 worldPos, float maxProbe)
        {
            try
            {
                return WaterManager.GetHeightAboveWater(worldPos, maxProbe);
            }
            catch
            {
                return worldPos.y - Datum.LocalSeaY;
            }
        }

        private static Vector3 SafePositionOnWater(Vector3 worldPos)
        {
            try
            {
                return WaterManager.GetPositionOnWater(worldPos);
            }
            catch
            {
                return new Vector3(worldPos.x, Datum.LocalSeaY, worldPos.z);
            }
        }

        private static bool IsOpenWaterColumn(Vector3 upperPos, Vector3 waterPos)
        {
            int mask = PhysicsLayers.StaticsMask | PhysicsLayers.ShipsMask;

            Vector3 top = new Vector3(waterPos.x, Mathf.Max(upperPos.y, waterPos.y + 2f), waterPos.z);
            Vector3 bottom = new Vector3(waterPos.x, waterPos.y - 0.5f, waterPos.z);

            RaycastHit hit;
            if (Physics.Linecast(top, bottom, out hit, mask) && hit.point.y > waterPos.y + 0.1f)
                return false;

            Vector3 directlyUnder = SafePositionOnWater(upperPos);
            Vector3 directlyBottom = new Vector3(directlyUnder.x, directlyUnder.y - 0.5f, directlyUnder.z);
            if (Physics.Linecast(upperPos, directlyBottom, out hit, mask) && hit.point.y > directlyUnder.y + 0.1f)
                return false;

            return true;
        }

        private bool TryInitializeEffects(AircraftWaterSprayPlugin plugin)
        {
            SprayTemplateSet templates;
            if (!plugin.TryGetTemplates(out templates))
                return false;

            CacheAircraftDimensions();

            Transform datumOrigin = Datum.origin;
            _emitterRoot = new GameObject($"AircraftJetWaterSpray_{_aircraft.name}");
            if (datumOrigin != null)
            {
                _emitterRoot.transform.SetParent(datumOrigin, false);
            }

            int maxParticles = plugin.MaxParticlesPerSystem;

            if (templates.MistTemplate != null)
            {
                _exhaustEmitter = CreateJetEmitter(templates.MistTemplate, SprayLayerKind.ExhaustRoosterTail, datumOrigin, maxParticles);
                _leftVortexEmitter = CreateJetEmitter(templates.MistTemplate, SprayLayerKind.LeftWingtipVortex, datumOrigin, maxParticles);
                _rightVortexEmitter = CreateJetEmitter(templates.MistTemplate, SprayLayerKind.RightWingtipVortex, datumOrigin, maxParticles);
            }

            // Create continuous procedural water surface trail ribbon parented directly to Datum.origin
            Material trailMat = plugin.GetOrCreateSurfaceTrailMaterial();
            if (trailMat != null)
            {
                GameObject ribbonObj = new GameObject($"AircraftWaterSurfaceTrail_{_aircraft.name}");
                if (datumOrigin != null)
                {
                    ribbonObj.transform.SetParent(datumOrigin, false);
                }
                ribbonObj.transform.localPosition = Vector3.zero;
                ribbonObj.transform.localRotation = Quaternion.identity;
                ribbonObj.transform.localScale = Vector3.one;

                _surfaceTrailRibbon = ribbonObj.AddComponent<WaterSurfaceTrailRibbon>();
                _surfaceTrailRibbon.Initialize(trailMat);
            }

            if (_exhaustEmitter == null && _leftVortexEmitter == null && _rightVortexEmitter == null && _surfaceTrailRibbon == null)
            {
                Destroy(_emitterRoot);
                _emitterRoot = null;
                return false;
            }

            _emittersInitialized = true;
            plugin.Verbose($"Initialized continuous water trail ribbon + 3D mist plumes on '{_aircraft.name}' (width={_aircraftWidth:F1}m, length={_aircraftLength:F1}m).");
            return true;
        }

        private JetSprayEmitter CreateJetEmitter(
            ParticleSystem template,
            SprayLayerKind kind,
            Transform datumOrigin,
            int maxParticles)
        {
            if (template == null || _emitterRoot == null)
                return null;

            GameObject cloneObj = Instantiate(template.gameObject, _emitterRoot.transform);
            cloneObj.name = kind.ToString();
            cloneObj.transform.localPosition = Vector3.zero;
            cloneObj.transform.localRotation = Quaternion.identity;
            cloneObj.transform.localScale = Vector3.one;

            for (int i = cloneObj.transform.childCount - 1; i >= 0; i--)
            {
                Destroy(cloneObj.transform.GetChild(i).gameObject);
            }

            StripNonParticleComponents(cloneObj);

            if (!cloneObj.activeSelf)
                cloneObj.SetActive(true);

            ParticleSystem ps = cloneObj.GetComponent<ParticleSystem>();
            if (ps == null)
            {
                Destroy(cloneObj);
                return null;
            }

            ParticleSystemRenderer renderer = cloneObj.GetComponent<ParticleSystemRenderer>();
            if (renderer != null)
            {
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
            }

            ParticleSystem.MainModule main = ps.main;
            ParticleSystem.EmissionModule emission = ps.emission;
            ParticleSystem.ShapeModule shape = ps.shape;
            ParticleSystem.VelocityOverLifetimeModule velOverLife = ps.velocityOverLifetime;
            ParticleSystem.ForceOverLifetimeModule forceOverLife = ps.forceOverLifetime;
            ParticleSystem.LimitVelocityOverLifetimeModule limitVel = ps.limitVelocityOverLifetime;
            ParticleSystem.SizeOverLifetimeModule sizeOverLife = ps.sizeOverLifetime;
            ParticleSystem.ColorOverLifetimeModule colorOverLife = ps.colorOverLifetime;
            ParticleSystem.RotationOverLifetimeModule rotOverLife = ps.rotationOverLifetime;
            ParticleSystem.NoiseModule noise = ps.noise;
            ParticleSystem.InheritVelocityModule inheritVel = ps.inheritVelocity;

            main.playOnAwake = false;
            main.loop = true;
            main.startSize3D = false;
            main.startRotation3D = false;
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.maxParticles = Mathf.Max(main.maxParticles, maxParticles);
            main.emitterVelocityMode = ParticleSystemEmitterVelocityMode.Custom;

            if (datumOrigin != null)
            {
                main.simulationSpace = ParticleSystemSimulationSpace.Custom;
                main.customSimulationSpace = datumOrigin;
            }
            else
            {
                main.simulationSpace = ParticleSystemSimulationSpace.World;
            }

            velOverLife.enabled = false;
            forceOverLife.enabled = false;
            inheritVel.enabled = true;
            inheritVel.mode = ParticleSystemInheritVelocityMode.Initial;
            inheritVel.curve = new ParticleSystem.MinMaxCurve(0.55f);

            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.rotation = Vector3.zero;
            shape.scale = Vector3.one;

            if (kind == SprayLayerKind.ExhaustRoosterTail)
            {
                main.gravityModifier = new ParticleSystem.MinMaxCurve(0.55f);
                shape.angle = 26f;
                shape.radius = 1.6f;

                limitVel.enabled = true;
                limitVel.separateAxes = false;
                limitVel.limit = new ParticleSystem.MinMaxCurve(14f);
                limitVel.dampen = 0.08f;

                AnimationCurve sizeCurve = new AnimationCurve(
                    new Keyframe(0f, 0.38f),
                    new Keyframe(0.32f, 1.35f),
                    new Keyframe(1f, 2.65f)
                );
                sizeOverLife.enabled = true;
                sizeOverLife.separateAxes = false;
                sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, sizeCurve);

                rotOverLife.enabled = true;
                rotOverLife.separateAxes = false;
                rotOverLife.z = new ParticleSystem.MinMaxCurve(-1.4f, 1.4f);

                noise.enabled = true;
                noise.strength = new ParticleSystem.MinMaxCurve(1.8f);
                noise.frequency = 0.35f;
                noise.scrollSpeed = 0.7f;
            }
            else
            {
                main.gravityModifier = new ParticleSystem.MinMaxCurve(0.35f);
                shape.angle = 30f;
                shape.radius = 1.2f;

                limitVel.enabled = true;
                limitVel.separateAxes = false;
                limitVel.limit = new ParticleSystem.MinMaxCurve(12f);
                limitVel.dampen = 0.10f;

                AnimationCurve sizeCurve = new AnimationCurve(
                    new Keyframe(0f, 0.32f),
                    new Keyframe(0.35f, 1.45f),
                    new Keyframe(1f, 2.85f)
                );
                sizeOverLife.enabled = true;
                sizeOverLife.separateAxes = false;
                sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, sizeCurve);

                float swirlSign = kind == SprayLayerKind.LeftWingtipVortex ? 1f : -1f;
                rotOverLife.enabled = true;
                rotOverLife.separateAxes = false;
                rotOverLife.z = new ParticleSystem.MinMaxCurve(swirlSign * 0.5f, swirlSign * 1.9f);

                noise.enabled = true;
                noise.strength = new ParticleSystem.MinMaxCurve(2.2f);
                noise.frequency = 0.30f;
                noise.scrollSpeed = 0.65f;
            }

            Gradient fadeGradient = new Gradient();
            fadeGradient.SetKeys(
                new[]
                {
                    new GradientColorKey(Color.white, 0f),
                    new GradientColorKey(Color.white, 1f)
                },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(1f, 0.10f),
                    new GradientAlphaKey(0.68f, 0.48f),
                    new GradientAlphaKey(0f, 1f)
                }
            );
            colorOverLife.enabled = true;
            colorOverLife.color = new ParticleSystem.MinMaxGradient(fadeGradient);

            emission.burstCount = 0;
            emission.rateOverDistance = 0f;

            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            return new JetSprayEmitter
            {
                Kind = kind,
                Transform = cloneObj.transform,
                System = ps,
                Main = main,
                Emission = emission,
                Shape = shape,
                LimitVelocity = limitVel,
                BaseColor = Color.white
            };
        }

        private void RebindCustomSimSpace(Transform datumOrigin)
        {
            RebindOne(_exhaustEmitter, datumOrigin);
            RebindOne(_leftVortexEmitter, datumOrigin);
            RebindOne(_rightVortexEmitter, datumOrigin);
        }

        private static void RebindOne(JetSprayEmitter emitter, Transform datumOrigin)
        {
            if (emitter == null || emitter.System == null)
                return;

            emitter.Main.simulationSpace = ParticleSystemSimulationSpace.Custom;
            emitter.Main.customSimulationSpace = datumOrigin;
        }

        private static void StripNonParticleComponents(GameObject root)
        {
            Collider[] colliders = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
                Destroy(colliders[i]);

            AudioSource[] audioSources = root.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < audioSources.Length; i++)
                Destroy(audioSources[i]);

            MonoBehaviour[] behaviours = root.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < behaviours.Length; i++)
                Destroy(behaviours[i]);
        }

        private static void StopEmitter(JetSprayEmitter emitter)
        {
            if (emitter != null && emitter.System != null && emitter.System.isPlaying)
            {
                emitter.System.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }
        }

        private void StopAllEffects(float surfaceOpacity)
        {
            if (_anyMistPlaying)
            {
                StopEmitter(_exhaustEmitter);
                StopEmitter(_leftVortexEmitter);
                StopEmitter(_rightVortexEmitter);
                _anyMistPlaying = false;
            }

            if (_surfaceTrailRibbon != null)
            {
                _surfaceTrailRibbon.EndSegment();
                _surfaceTrailRibbon.TickAndRebuildMesh(surfaceOpacity);
            }
        }

        private void OnDisable()
        {
            StopAllEffects(1f);
        }

        private void OnDestroy()
        {
            if (_emitterRoot != null)
            {
                StopEmitter(_exhaustEmitter);
                StopEmitter(_leftVortexEmitter);
                StopEmitter(_rightVortexEmitter);

                Destroy(_emitterRoot, Mathf.Clamp(_lastMaxLifetime + 1.5f, 3f, 15f));
                _emitterRoot = null;
            }

            if (_surfaceTrailRibbon != null)
            {
                _surfaceTrailRibbon.MarkOrphaned();
                _surfaceTrailRibbon = null;
            }

            _exhaustEmitter = null;
            _leftVortexEmitter = null;
            _rightVortexEmitter = null;
            _emittersInitialized = false;
            _anyMistPlaying = false;
        }
    }
}
