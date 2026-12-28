// Assets/Scripts/VoxelEngine/GridSystem/UI/EngineWorksStudioView.cs
//
// Isolated AAA 3D RenderTexture preview studio for Engine Works (18.48.5).
// - All studio textures, radial deck maps, softbox Cubemap, turntable meshes,
//   and materials are persistent static caches cleared ONLY on SubsystemRegistration
//   (panel close/reopen disposes only per-session rig meshes & RenderTexture — zero hitch!).
// - Sleek near-flat brushed dark-gunmetal dyno deck (ultra-subtle _BumpScale 0.05)
//   with seamless radial-vignette floor fading into the #0B0F14 camera backdrop.
// - Softened softbox reflections & 3-point lighting, camera-basis pan, baked MinY
//   deck-clearance lift, soft contact shadow, zero Update() loops, zero per-frame allocs.

using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using VoxelEngine.Maritime;

namespace VoxelEngine.GridSystem.UI
{
    public static class EngineWorksStudioView
    {
        private const int PreviewLayer = 31;
        private static readonly Vector3 StudioOrigin = new(0f, -640f, 0f);
        private static readonly Color BackdropColor = new(0.043f, 0.059f, 0.078f, 1f); // #0B0F14
        private const float PlinthTopY = -0.408f;
        private const float DeckClearanceY = PlinthTopY + 0.014f;
        private const int MaxRtW = 1920;
        private const int MaxRtH = 1200;

        private static float _yaw = 38f;
        private static float _pitch = 19f;
        private static float _dist = 2.75f;
        private static float _targetDist = 2.75f;
        private static Vector3 _panOffset = Vector3.zero;
        private static bool _autoRotate = true;
        private static bool _exploded;
        private static float _explodeCur;

        // Persistent static studio asset caches (created once, cleared ONLY on SubsystemRegistration)
        private static Material _deckMat, _collarMat, _rimMat, _boltMat, _shadowMat, _vignetteMat;
        private static Texture2D _shadowTex, _vignetteTex, _deckAlb, _deckNrm, _deckMg;
        private static Cubemap _studioCubemap;
        private static Mesh _plinthMesh, _collarMesh, _ringMesh, _boltRingMesh;

        // Per-session scene objects (disposed on panel close)
        private static GameObject _studioRoot;
        private static Camera _cam;
        private static RenderTexture _rt;
        private static int _rtW, _rtH;
        private static Transform _shadowQuad;
        private static Transform _modelPivot;
        private static EngineWorksRig _rig;
        private static EngineWorksSpec _lastSpec;
        private static bool _hasSpec;
        private static int _lastDetachFrame = -1;
        private static int _sessionToken;
        private static GridEngineWorks _boundEngine;
        private static VisualElement _frameEl;
        private static Image _activeImage;
        private static Label _diagLabel;
        private static VisualElement _diagChip;
        private static IVisualElementScheduledItem _tickItem;

        // Drag latch state (0 = none, 1 = orbit, 2 = pan)
        private static int _dragMode;
        private static Vector2 _lastScreenPos;
        private static double _lastTickTime;
        private static float _resizeSettleAccum;
        private static int _pendingW, _pendingH;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            TeardownNow();
            DestroyCachedAssets();
            _yaw = 38f; _pitch = 19f; _dist = 2.75f; _targetDist = 2.75f; _panOffset = Vector3.zero;
            _autoRotate = true; _exploded = false; _explodeCur = 0f;
            _hasSpec = false; _dragMode = 0;
        }

        private static void DestroyCachedAssets()
        {
            if (_plinthMesh != null)    { Object.Destroy(_plinthMesh); _plinthMesh = null; }
            if (_collarMesh != null)    { Object.Destroy(_collarMesh); _collarMesh = null; }
            if (_ringMesh != null)      { Object.Destroy(_ringMesh); _ringMesh = null; }
            if (_boltRingMesh != null)  { Object.Destroy(_boltRingMesh); _boltRingMesh = null; }
            if (_shadowTex != null)     { Object.Destroy(_shadowTex); _shadowTex = null; }
            if (_vignetteTex != null)   { Object.Destroy(_vignetteTex); _vignetteTex = null; }
            if (_deckAlb != null)       { Object.Destroy(_deckAlb); _deckAlb = null; }
            if (_deckNrm != null)       { Object.Destroy(_deckNrm); _deckNrm = null; }
            if (_deckMg != null)        { Object.Destroy(_deckMg); _deckMg = null; }
            if (_studioCubemap != null) { Object.Destroy(_studioCubemap); _studioCubemap = null; }
            if (_deckMat != null)       { Object.Destroy(_deckMat); _deckMat = null; }
            if (_collarMat != null)     { Object.Destroy(_collarMat); _collarMat = null; }
            if (_rimMat != null)        { Object.Destroy(_rimMat); _rimMat = null; }
            if (_boltMat != null)       { Object.Destroy(_boltMat); _boltMat = null; }
            if (_shadowMat != null)     { Object.Destroy(_shadowMat); _shadowMat = null; }
            if (_vignetteMat != null)   { Object.Destroy(_vignetteMat); _vignetteMat = null; }
        }

        public static VisualElement CreateViewport(GridEngineWorks ew, System.Action onEnvChanged = null)
        {
            _boundEngine = ew;
            int initW = Mathf.Clamp(Mathf.RoundToInt(Screen.width * 0.64f), 640, MaxRtW);
            int initH = Mathf.Clamp(Mathf.RoundToInt(Screen.height * 0.80f), 420, MaxRtH);
            EnsureStudio(initW, initH);
            SyncEngine(ew);

            var frame = new VisualElement();
            frame.style.flexGrow = 1;
            frame.style.backgroundColor = BackdropColor;
            frame.style.borderTopWidth = 1; frame.style.borderBottomWidth = 1;
            frame.style.borderLeftWidth = 1; frame.style.borderRightWidth = 1;
            Color bd = new Color(1f, 1f, 1f, 0.09f);
            frame.style.borderTopColor = bd; frame.style.borderBottomColor = bd;
            frame.style.borderLeftColor = bd; frame.style.borderRightColor = bd;
            frame.style.borderTopLeftRadius = 8; frame.style.borderTopRightRadius = 8;
            frame.style.borderBottomLeftRadius = 8; frame.style.borderBottomRightRadius = 8;
            frame.style.overflow = Overflow.Hidden;
            frame.style.position = Position.Relative;
            _frameEl = frame;

            var img = new Image { image = _rt, scaleMode = ScaleMode.ScaleAndCrop };
            img.pickingMode = PickingMode.Ignore;
            img.style.flexGrow = 1;
            img.style.width = new Length(100f, LengthUnit.Percent);
            img.style.height = new Length(100f, LengthUnit.Percent);
            frame.Add(img);
            _activeImage = img;

            var drag = new VisualElement { name = "EngineWorksDragSurface" };
            drag.pickingMode = PickingMode.Position;
            drag.style.position = Position.Absolute;
            drag.style.left = 0; drag.style.top = 0; drag.style.right = 0; drag.style.bottom = 0;
            drag.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 0) { _dragMode = 1; _autoRotate = false; }
                else if (evt.button == 1 || evt.button == 2) { _dragMode = 2; }
                else return;
                _lastScreenPos = ReadLiveMouseScreenPos(evt.position);
                evt.StopPropagation();
            });
            drag.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (_dragMode == 0) return;
                if (UnityEngine.InputSystem.Mouse.current == null)
                {
                    Vector2 cur = evt.position;
                    Vector2 dYUp = new(cur.x - _lastScreenPos.x, -(cur.y - _lastScreenPos.y));
                    _lastScreenPos = cur;
                    ApplyDragDelta(dYUp);
                    evt.StopPropagation();
                }
            });
            drag.RegisterCallback<PointerUpEvent>(evt =>
            {
                _dragMode = 0;
                evt.StopPropagation();
            });
            drag.RegisterCallback<WheelEvent>(evt =>
            {
                _targetDist = Mathf.Clamp(_targetDist + evt.delta.y * 0.09f, 1.65f, 5.8f);
                evt.StopPropagation();
            });
            frame.Add(drag);

            string layoutNote = GridEngineWorks.GetLayoutNote(ew.Spec.config, ew.Spec.cylinders);
            var badge = MakePill(
                $"{ew.Spec.config.ToString().ToUpperInvariant()}  ·  {layoutNote}  ·  {GridEngineWorks.Fmt(ew.LastSheet.displacementL, "0.#")} L",
                new Color(0.90f, 0.94f, 0.98f));
            badge.style.left = 14; badge.style.top = 12;
            frame.Add(badge);

            _diagChip = new VisualElement();
            _diagChip.pickingMode = PickingMode.Ignore;
            _diagChip.style.position = Position.Absolute;
            _diagChip.style.right = 14; _diagChip.style.top = 12;
            _diagChip.style.maxWidth = new Length(52f, LengthUnit.Percent);
            _diagChip.style.paddingLeft = 10; _diagChip.style.paddingRight = 10;
            _diagChip.style.paddingTop = 5; _diagChip.style.paddingBottom = 5;
            _diagChip.style.borderLeftWidth = 3;
            _diagChip.style.borderTopLeftRadius = 5; _diagChip.style.borderTopRightRadius = 5;
            _diagChip.style.borderBottomLeftRadius = 5; _diagChip.style.borderBottomRightRadius = 5;
            _diagLabel = new Label();
            _diagLabel.pickingMode = PickingMode.Ignore;
            _diagLabel.style.fontSize = 11;
            _diagLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            _diagLabel.style.whiteSpace = WhiteSpace.Normal;
            _diagChip.Add(_diagLabel);
            frame.Add(_diagChip);
            UpdateDiagChip(ew);

            var hint = MakePill("L-Drag Orbit  ·  R/M-Drag Pan  ·  Scroll Zoom", new Color(0.76f, 0.83f, 0.90f));
            hint.style.left = 14; hint.style.bottom = 12;
            hint.style.fontSize = 10;
            hint.style.unityFontStyleAndWeight = FontStyle.Normal;
            frame.Add(hint);

            var bar = new VisualElement();
            bar.style.position = Position.Absolute;
            bar.style.right = 14; bar.style.bottom = 10;
            bar.style.flexDirection = FlexDirection.Row;

            Button ToolBtn(string text, bool active, System.Action<Button> act)
            {
                var b = new Button { text = text };
                b.clicked += () => act(b);
                b.style.fontSize = 11;
                b.style.unityFontStyleAndWeight = FontStyle.Bold;
                b.style.height = 28;
                b.style.paddingLeft = 11; b.style.paddingRight = 11;
                b.style.marginLeft = 6; b.style.marginTop = 0; b.style.marginBottom = 0;
                b.style.borderTopLeftRadius = 5; b.style.borderTopRightRadius = 5;
                b.style.borderBottomLeftRadius = 5; b.style.borderBottomRightRadius = 5;
                b.style.borderTopWidth = 1; b.style.borderBottomWidth = 1;
                b.style.borderLeftWidth = 1; b.style.borderRightWidth = 1;
                StyleToolBtn(b, active);
                return b;
            }

            bar.Add(ToolBtn("Reset", false, _ =>
            {
                _yaw = 38f; _pitch = 19f;
                _targetDist = _rig != null ? Mathf.Max(2.35f, _rig.BoundsRadius * 2.08f) : 2.75f;
                _panOffset = Vector3.zero;
                ApplyCamera();
            }));
            bar.Add(ToolBtn(_autoRotate ? "Spin: ON" : "Spin", _autoRotate, btn =>
            {
                _autoRotate = !_autoRotate;
                btn.text = _autoRotate ? "Spin: ON" : "Spin";
                StyleToolBtn(btn, _autoRotate);
            }));
            bar.Add(ToolBtn(_exploded ? "Assembled" : "Exploded", _exploded, btn =>
            {
                _exploded = !_exploded;
                btn.text = _exploded ? "Assembled" : "Exploded";
                StyleToolBtn(btn, _exploded);
            }));
            bar.Add(ToolBtn($"Env: {EnvLabel(ew.PreviewEnv)}", ew.PreviewEnv != EnginePreviewEnv.Site, btn =>
            {
                ew.CyclePreviewEnv(1);
                btn.text = $"Env: {EnvLabel(ew.PreviewEnv)}";
                StyleToolBtn(btn, ew.PreviewEnv != EnginePreviewEnv.Site);
                UpdateDiagChip(ew);
                onEnvChanged?.Invoke();
            }));
            frame.Add(bar);

            int myToken = ++_sessionToken;
            _lastTickTime = Time.realtimeSinceStartupAsDouble;
            _tickItem?.Pause();
            _tickItem = frame.schedule.Execute(TickPreview).Every(16);

            frame.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                _dragMode = 0;
                _lastDetachFrame = Time.frameCount;
                _tickItem?.Pause();
                VoxelEngine.UI.GameUIController.Instance?.StartCoroutine(DelayedTeardown(myToken));
            });

            ApplyCamera();
            RenderIsolated();
            return frame;
        }

        private static string EnvLabel(EnginePreviewEnv env) => env switch
        {
            EnginePreviewEnv.OneAtm => "1 atm",
            EnginePreviewEnv.Vacuum => "Vacuum",
            _                       => "Site",
        };

        private static Vector2 ReadLiveMouseScreenPos(Vector2 fallback)
        {
            var m = UnityEngine.InputSystem.Mouse.current;
            return m != null ? m.position.ReadValue() : fallback;
        }

        private static void ApplyDragDelta(Vector2 d)
        {
            if (_dragMode == 1)
            {
                _yaw += d.x * 0.36f;
                _pitch = Mathf.Clamp(_pitch + d.y * 0.28f, -14f, 72f);
            }
            else if (_dragMode == 2)
            {
                Quaternion camRot = Quaternion.Euler(_pitch, _yaw, 0f);
                Vector3 camRight = camRot * Vector3.right;
                Vector3 camUp    = camRot * Vector3.up;
                float scale = 0.0022f * _dist;
                _panOffset -= (camRight * d.x + camUp * d.y) * scale;
                _panOffset.x = Mathf.Clamp(_panOffset.x, -1.25f, 1.25f);
                _panOffset.y = Mathf.Clamp(_panOffset.y, -0.55f, 0.95f);
                _panOffset.z = Mathf.Clamp(_panOffset.z, -1.25f, 1.25f);
            }
        }

        private static Label MakePill(string text, Color fg)
        {
            var l = new Label(text);
            l.pickingMode = PickingMode.Ignore;
            l.style.position = Position.Absolute;
            l.style.paddingLeft = 10; l.style.paddingRight = 10;
            l.style.paddingTop = 5; l.style.paddingBottom = 5;
            l.style.fontSize = 11;
            l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.color = fg;
            l.style.backgroundColor = new Color(0.043f, 0.059f, 0.086f, 0.86f);
            l.style.borderTopWidth = 1; l.style.borderBottomWidth = 1;
            l.style.borderLeftWidth = 1; l.style.borderRightWidth = 1;
            Color b = new Color(1f, 1f, 1f, 0.08f);
            l.style.borderTopColor = b; l.style.borderBottomColor = b;
            l.style.borderLeftColor = b; l.style.borderRightColor = b;
            l.style.borderTopLeftRadius = 5; l.style.borderTopRightRadius = 5;
            l.style.borderBottomLeftRadius = 5; l.style.borderBottomRightRadius = 5;
            return l;
        }

        private static void StyleToolBtn(Button b, bool active)
        {
            Color border = active ? new Color(0.18f, 0.72f, 0.84f, 0.9f) : new Color(1f, 1f, 1f, 0.14f);
            b.style.borderTopColor = border; b.style.borderBottomColor = border;
            b.style.borderLeftColor = border; b.style.borderRightColor = border;
            b.style.backgroundColor = active ? new Color(0.09f, 0.28f, 0.36f, 0.96f) : new Color(0.055f, 0.075f, 0.11f, 0.90f);
            b.style.color = active ? Color.white : new Color(0.84f, 0.89f, 0.95f);
        }

        private static void UpdateDiagChip(GridEngineWorks ew)
        {
            if (_diagChip == null || _diagLabel == null || ew == null) return;
            var s = ew.LastSheet;
            if (s.IsMechanicallyValid && !s.airStarved)
            {
                _diagChip.style.display = DisplayStyle.None;
                return;
            }
            if (!s.IsMechanicallyValid)
            {
                _diagChip.style.backgroundColor = new Color(0.22f, 0.07f, 0.07f, 0.90f);
                _diagChip.style.borderLeftColor = new Color(0.95f, 0.34f, 0.28f);
                _diagLabel.style.color = new Color(1.0f, 0.82f, 0.78f);
                _diagLabel.text = (s.mechRefusals & EngineRefusalFlags.KnockLimitExceeded) != 0
                    ? "HEADS · Compression > fuel knock limit"
                    : (s.mechRefusals & EngineRefusalFlags.IntakeOversized) != 0
                    ? "INTAKE · Exceeds block volume"
                    : "COOLING · Heat exceeds cooling capacity";
            }
            else
            {
                _diagChip.style.backgroundColor = new Color(0.22f, 0.15f, 0.05f, 0.90f);
                _diagChip.style.borderLeftColor = new Color(0.96f, 0.68f, 0.20f);
                _diagLabel.style.color = new Color(1.0f, 0.88f, 0.66f);
                _diagLabel.text = $"AIR · {ew.AirDiagnostics}";
            }
            _diagChip.style.display = DisplayStyle.Flex;
        }

        private static System.Collections.IEnumerator DelayedTeardown(int token)
        {
            yield return null;
            if (token == _sessionToken && Time.frameCount > _lastDetachFrame)
                TeardownNow();
        }

        /// <summary>Disposes ONLY per-session rig meshes, scene objects, and RenderTexture (keeps static caches warm!).</summary>
        public static void TeardownNow()
        {
            _dragMode = 0;
            _tickItem?.Pause();
            _tickItem = null;
            _frameEl = null;
            _activeImage = null;
            _diagChip = null;
            _diagLabel = null;
            _boundEngine = null;

            _rig?.Dispose();
            _rig = null;
            _hasSpec = false;

            if (_cam != null) _cam.targetTexture = null;
            if (_studioRoot != null)
            {
                Object.Destroy(_studioRoot);
                _studioRoot = null;
            }
            _cam = null;
            _modelPivot = null;
            _shadowQuad = null;

            ReleaseRt();
        }

        private static void ReleaseRt()
        {
            if (_cam != null) _cam.targetTexture = null;
            if (_rt != null)
            {
                _rt.Release();
                Object.Destroy(_rt);
                _rt = null;
            }
            _rtW = _rtH = 0;
        }

        private static void EnsureRtSize(int w, int h)
        {
            w = Mathf.Clamp(w, 320, MaxRtW);
            h = Mathf.Clamp(h, 240, MaxRtH);
            if (_rt != null && _rtW == w && _rtH == h) return;

            ReleaseRt();
            const int aa = 4;
            _rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32)
            {
                name = "EngineWorksPreviewRT",
                antiAliasing = aa,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            _rt.Create();
            _rtW = w;
            _rtH = h;
            if (_cam != null)
            {
                _cam.targetTexture = _rt;
                _cam.aspect = w / (float)h;
            }
            if (_activeImage != null) _activeImage.image = _rt;
        }

        /// <summary>Lean persistent 32x32 softbox reflection Cubemap with calm studio strips.</summary>
        private static Cubemap MakeStudioSoftboxCubemap(int size = 32)
        {
            var cube = new Cubemap(size, TextureFormat.RGBAHalf, true)
            {
                name = "EngineWorksStudioSoftboxCube",
                hideFlags = HideFlags.HideAndDontSave,
            };

            var faces = new[]
            {
                CubemapFace.PositiveX, CubemapFace.NegativeX,
                CubemapFace.PositiveY, CubemapFace.NegativeY,
                CubemapFace.PositiveZ, CubemapFace.NegativeZ,
            };

            var cols = new Color[size * size];
            for (int f = 0; f < 6; f++)
            {
                var face = faces[f];
                for (int y = 0; y < size; y++)
                {
                    float v = (y + 0.5f) / size * 2f - 1f;
                    for (int x = 0; x < size; x++)
                    {
                        float u = (x + 0.5f) / size * 2f - 1f;
                        Vector3 d = face switch
                        {
                            CubemapFace.PositiveX => new Vector3( 1f, -v, -u),
                            CubemapFace.NegativeX => new Vector3(-1f, -v,  u),
                            CubemapFace.PositiveY => new Vector3( u,  1f,  v),
                            CubemapFace.NegativeY => new Vector3( u, -1f, -v),
                            CubemapFace.PositiveZ => new Vector3( u, -v,  1f),
                            _                     => new Vector3(-u, -v, -1f),
                        };
                        d.Normalize();

                        Color c = Color.Lerp(new Color(0.048f, 0.062f, 0.082f), new Color(0.11f, 0.14f, 0.18f), Mathf.Clamp01(d.y * 0.5f + 0.5f));
                        // Balanced softbox strips (no clipped white/orange streaks!)
                        if (d.y > 0.58f && d.x > -0.25f && d.x < 0.72f && Mathf.Abs(d.z) < 0.55f)
                            c += new Color(1.25f, 1.18f, 1.06f);
                        if (d.x < -0.58f && d.y > 0.05f && d.y < 0.65f && Mathf.Abs(d.z) < 0.68f)
                            c += new Color(0.55f, 0.72f, 0.96f);
                        if (d.z > 0.64f && d.y > 0.15f && d.y < 0.78f && Mathf.Abs(d.x) < 0.62f)
                            c += new Color(0.85f, 1.02f, 1.24f);
                        if (Mathf.Abs(d.y) < 0.10f)
                            c += new Color(0.14f, 0.17f, 0.22f);
                        cols[y * size + x] = c;
                    }
                }
                cube.SetPixels(cols, face);
            }
            cube.Apply(true, true);
            return cube;
        }

        private static Texture2D MakeRadialAlphaTex(int size, Color rgb, float maxAlpha, float power)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            var px = new Color32[size * size];
            byte r = (byte)Mathf.Clamp(Mathf.RoundToInt(rgb.r * 255f), 0, 255);
            byte g = (byte)Mathf.Clamp(Mathf.RoundToInt(rgb.g * 255f), 0, 255);
            byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(rgb.b * 255f), 0, 255);
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float t = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                    float a = Mathf.Pow(t, power) * maxAlpha;
                    px[y * size + x] = new Color32(r, g, b, (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        private static Mesh MakePerimeterBoltsMesh(float ringRadius, float yPos, int count, float boltR, float boltH)
        {
            var v = new System.Collections.Generic.List<Vector3>();
            var uv = new System.Collections.Generic.List<Vector2>();
            var t = new System.Collections.Generic.List<int>();

            const int sides = 6;
            for (int i = 0; i < count; i++)
            {
                float a = (i / (float)count) * Mathf.PI * 2f;
                Vector3 c = new(Mathf.Cos(a) * ringRadius, yPos, Mathf.Sin(a) * ringRadius);
                int bIdx = v.Count;
                for (int s = 0; s < sides; s++)
                {
                    float sa = (s / (float)sides) * Mathf.PI * 2f;
                    float cx = Mathf.Cos(sa) * boltR, cz = Mathf.Sin(sa) * boltR;
                    v.Add(c + new Vector3(cx, 0f, cz)); uv.Add(new Vector2(s / (float)sides, 0f));
                    v.Add(c + new Vector3(cx * 0.9f, boltH, cz * 0.9f)); uv.Add(new Vector2(s / (float)sides, 1f));
                }
                for (int s = 0; s < sides; s++)
                {
                    int n = (s + 1) % sides;
                    int p = bIdx + s * 2, q = bIdx + n * 2;
                    t.Add(p); t.Add(p + 1); t.Add(q + 1);
                    t.Add(p); t.Add(q + 1); t.Add(q);
                }
                int topC = v.Count;
                v.Add(c + new Vector3(0f, boltH, 0f)); uv.Add(new Vector2(0.5f, 0.5f));
                for (int s = 0; s < sides; s++)
                {
                    int n = (s + 1) % sides;
                    t.Add(topC); t.Add(bIdx + n * 2 + 1); t.Add(bIdx + s * 2 + 1);
                }
            }

            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(v);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(t, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        private static void EnsureStaticStudioAssets()
        {
            if (_deckMat != null) return;

            _studioCubemap = MakeStudioSoftboxCubemap(32);
            EngineWorksMeshBuilder.MakeRadialDeckMaps(128, out _deckAlb, out _deckNrm, out _deckMg);

            var sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            _deckMat = MakeStudioMat(sh, Color.white, 1.0f, 1.0f, null);
            if (_deckMat.HasProperty("_BaseMap")) _deckMat.SetTexture("_BaseMap", _deckAlb);
            if (_deckMat.HasProperty("_MainTex")) _deckMat.SetTexture("_MainTex", _deckAlb);
            if (_deckMat.HasProperty("_BumpMap")) { _deckMat.SetTexture("_BumpMap", _deckNrm); _deckMat.SetFloat("_BumpScale", 0.05f); _deckMat.EnableKeyword("_NORMALMAP"); }
            if (_deckMat.HasProperty("_MetallicGlossMap")) { _deckMat.SetTexture("_MetallicGlossMap", _deckMg); _deckMat.EnableKeyword("_METALLICSPECGLOSSMAP"); }

            _collarMat = MakeStudioMat(sh, new Color(0.14f, 0.16f, 0.20f), 0.72f, 0.42f, null);
            _boltMat   = MakeStudioMat(sh, new Color(0.76f, 0.80f, 0.84f), 0.88f, 0.56f, null);
            _rimMat    = MakeStudioMat(sh, new Color(0.18f, 0.74f, 0.56f), 0.15f, 0.42f, new Color(0.05f, 0.24f, 0.16f));

            // Sleek near-flat bevelled gunmetal dyno deck (fine concentric seam lines, zero corrugation!)
            _plinthMesh = EngineWorksMeshBuilder.MakeLatheZ(new[]
            {
                new Vector2(0.95f, -0.044f),
                new Vector2(0.95f, -0.008f),
                new Vector2(0.92f,  0.000f),
                new Vector2(0.72f,  0.000f),
                new Vector2(0.715f, -0.002f),
                new Vector2(0.71f,  0.000f),
                new Vector2(0.42f,  0.000f),
                new Vector2(0.415f, -0.002f),
                new Vector2(0.41f,  0.000f),
            }, 64, true);

            _collarMesh = EngineWorksMeshBuilder.MakeLatheZ(new[]
            {
                new Vector2(1.010f, -0.068f),
                new Vector2(1.010f, -0.040f),
                new Vector2(0.992f, -0.036f),
                new Vector2(0.950f, -0.036f),
            }, 64, true);

            _boltRingMesh = MakePerimeterBoltsMesh(0.972f, PlinthTopY - 0.036f, 16, 0.013f, 0.010f);

            _ringMesh = EngineWorksMeshBuilder.MakeLatheZ(new[]
            {
                new Vector2(1.026f, -0.075f),
                new Vector2(1.026f, -0.067f),
                new Vector2(1.008f, -0.067f),
            }, 64, true);

            var spriteSh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent") ?? sh;

            _shadowTex = MakeRadialAlphaTex(128, Color.black, 0.62f, 2.8f);
            _shadowMat = new Material(spriteSh) { hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent };
            _shadowMat.mainTexture = _shadowTex;
            _shadowMat.color = new Color(0f, 0f, 0f, 0.60f);

            // Seamless dark-slate radial floor vignette fading cleanly to alpha 0 over #0B0F14 backdrop
            _vignetteTex = MakeRadialAlphaTex(128, new Color(0.095f, 0.120f, 0.155f), 0.72f, 2.4f);
            _vignetteMat = new Material(spriteSh) { hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent - 10 };
            _vignetteMat.mainTexture = _vignetteTex;
            _vignetteMat.color = Color.white;
        }

        private static void EnsureStudio(int initW, int initH)
        {
            if (_studioRoot != null && _cam != null)
            {
                if (_rt == null) EnsureRtSize(initW, initH);
                return;
            }
            TeardownNow();
            EnsureStaticStudioAssets();

            _studioRoot = new GameObject("EngineWorksPreviewStudio") { hideFlags = HideFlags.HideAndDontSave };
            _studioRoot.transform.position = StudioOrigin;
            _studioRoot.layer = PreviewLayer;

            _modelPivot = new GameObject("ModelPivot").transform;
            _modelPivot.gameObject.layer = PreviewLayer;
            _modelPivot.SetParent(_studioRoot.transform, false);

            MakeMeshObj("DynoPlinth",     _plinthMesh,   new Vector3(0f, PlinthTopY, 0f), Quaternion.Euler(-90f, 0f, 0f), _deckMat);
            MakeMeshObj("DynoCollar",     _collarMesh,   new Vector3(0f, PlinthTopY, 0f), Quaternion.Euler(-90f, 0f, 0f), _collarMat);
            MakeMeshObj("DynoCollarBolts", _boltRingMesh, Vector3.zero, Quaternion.identity, _boltMat);
            MakeMeshObj("StatusRing",     _ringMesh,     new Vector3(0f, PlinthTopY, 0f), Quaternion.Euler(-90f, 0f, 0f), _rimMat);

            // Seamless radial vignette floor quad under plinth (no harsh grey horizon line!)
            var vg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            vg.name = "FloorVignette";
            vg.layer = PreviewLayer;
            var vc = vg.GetComponent<Collider>(); if (vc != null) Object.Destroy(vc);
            vg.transform.SetParent(_studioRoot.transform, false);
            vg.transform.localPosition = new Vector3(0f, -0.495f, 0f);
            vg.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            vg.transform.localScale = new Vector3(8.5f, 8.5f, 1f);
            var vr = vg.GetComponent<Renderer>();
            vr.sharedMaterial = _vignetteMat;
            vr.shadowCastingMode = ShadowCastingMode.Off;
            vr.receiveShadows = false;

            var sq = GameObject.CreatePrimitive(PrimitiveType.Quad);
            sq.name = "SoftContactShadow";
            sq.layer = PreviewLayer;
            var sc = sq.GetComponent<Collider>(); if (sc != null) Object.Destroy(sc);
            _shadowQuad = sq.transform;
            _shadowQuad.SetParent(_studioRoot.transform, false);
            _shadowQuad.localPosition = new Vector3(0f, PlinthTopY + 0.0025f, 0f);
            _shadowQuad.localRotation = Quaternion.Euler(90f, 0f, 0f);
            _shadowQuad.localScale = new Vector3(1.55f, 1.85f, 1f);
            var sr = sq.GetComponent<Renderer>();
            sr.sharedMaterial = _shadowMat;
            sr.shadowCastingMode = ShadowCastingMode.Off;
            sr.receiveShadows = false;

            // Calm balanced 3-point studio lighting (zero clipped white/orange glare)
            AddPointLight("KeyLight",  new Vector3( 3.2f, 3.0f, -2.5f), new Color(1.00f, 0.95f, 0.89f), 18f, 14f);
            AddPointLight("FillLight", new Vector3(-3.4f, 1.6f, -2.0f), new Color(0.58f, 0.74f, 0.96f),  8f, 12f);
            AddPointLight("RimLight",  new Vector3(-0.4f, 2.7f,  3.5f), new Color(0.66f, 0.86f, 1.00f), 15f, 14f);

            var camGo = new GameObject("PreviewCamera") { layer = PreviewLayer };
            camGo.transform.SetParent(_studioRoot.transform, false);
            _cam = camGo.AddComponent<Camera>();
            _cam.enabled = false;
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = BackdropColor;
            _cam.fieldOfView = 34f;
            _cam.nearClipPlane = 0.08f;
            _cam.farClipPlane = 24f;
            _cam.cullingMask = 1 << PreviewLayer;
            EnsureRtSize(initW, initH);
        }

        private static void MakeMeshObj(string name, Mesh mesh, Vector3 pos, Quaternion rot, Material mat)
        {
            var go = new GameObject(name) { layer = PreviewLayer };
            go.transform.SetParent(_studioRoot.transform, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = true;
        }

        private static Material MakeStudioMat(Shader sh, Color c, float metallic, float smoothness, Color? emit)
        {
            var m = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            EngineWorksMeshBuilder.ForceOpaqueUrp(m);
            c.a = 1f;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
            if (emit.HasValue && m.HasProperty("_EmissionColor"))
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", emit.Value);
            }
            return m;
        }

        private static void AddPointLight(string name, Vector3 localPos, Color color, float intensity, float range)
        {
            var go = new GameObject(name) { layer = PreviewLayer };
            go.transform.SetParent(_studioRoot.transform, false);
            go.transform.localPosition = localPos;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = color;
            l.intensity = intensity;
            l.range = range;
            l.cullingMask = 1 << PreviewLayer;
        }

        private static void UpdateStatusRing(in EngineBalanceSheet s)
        {
            if (_rimMat == null) return;
            Color col = !s.IsMechanicallyValid
                ? new Color(0.95f, 0.32f, 0.26f)
                : s.airStarved
                ? new Color(0.96f, 0.68f, 0.20f)
                : new Color(0.18f, 0.80f, 0.56f);
            if (_rimMat.HasProperty("_BaseColor")) _rimMat.SetColor("_BaseColor", col);
            if (_rimMat.HasProperty("_Color")) _rimMat.SetColor("_Color", col);
            if (_rimMat.HasProperty("_EmissionColor")) _rimMat.SetColor("_EmissionColor", col * 0.30f);
        }

        private static void UpdateContactShadow()
        {
            if (_shadowQuad == null || _shadowMat == null || _rig == null) return;
            float lift01 = Mathf.Clamp01(_rig.LiftY / 0.42f);
            float alpha = Mathf.Lerp(0.60f, 0.20f, lift01);
            float spread = 1.0f + lift01 * 0.24f;
            _shadowMat.color = new Color(0f, 0f, 0f, alpha);
            _shadowQuad.localScale = new Vector3(1.55f * spread, 1.85f * spread, 1f);
        }

        private static void SyncEngine(GridEngineWorks ew)
        {
            if (ew == null || _modelPivot == null) return;
            var spec = ew.Spec;
            var sheet = ew.LastSheet;

            bool rebuild = _rig == null || !_hasSpec
                || _lastSpec.scale != spec.scale
                || _lastSpec.config != spec.config
                || _lastSpec.cylinders != spec.cylinders
                || _lastSpec.boreStroke != spec.boreStroke
                || Mathf.Abs(_lastSpec.intakeLitres - spec.intakeLitres) > 0.05f
                || _lastSpec.cooling != spec.cooling;

            if (rebuild)
            {
                _rig?.Dispose();
                float previewScale = spec.scale switch
                {
                    EngineScale.Small   => 0.88f,
                    EngineScale.Medium  => 1.00f,
                    EngineScale.Large   => 1.16f,
                    EngineScale.Massive => 1.32f,
                    _                   => 1.00f,
                };
                _rig = EngineWorksMeshBuilder.Build(in spec, in sheet, ew.Running, _explodeCur,
                    _modelPivot, PreviewLayer, previewScale, 0f, DeckClearanceY);
                _lastSpec = spec;
                _hasSpec = true;
                // Monumental framing for Large / Massive while keeping Small crisp & detailed.
                float distBias = spec.scale switch
                {
                    EngineScale.Small   => 1.98f,
                    EngineScale.Medium  => 2.08f,
                    EngineScale.Large   => 2.18f,
                    EngineScale.Massive => 2.28f,
                    _                   => 2.08f,
                };
                _targetDist = Mathf.Max(2.20f, _rig.BoundsRadius * distBias);
                if (_diagLabel != null)
                {
                    string dims = GridEngineWorks.GetScaleDimsLabel(spec.scale);
                    _diagLabel.text = $"{GridEngineWorks.GetScaleLabel(spec.scale)}  {dims}  ·  {GridEngineWorks.GetLayoutNote(spec.config, spec.cylinders)}  ·  {GridEngineWorks.Fmt(sheet.displacementL, "0.#")} L  ·  {GridEngineWorks.Fmt(sheet.ratedPowerKw, "0")} kW  ·  {GridEngineWorks.GetScaleEconomyTag(spec.scale)}";
                }
            }
            else
            {
                float heatRatio = sheet.coolingCapKw > 1f ? sheet.heatRejectionKw / sheet.coolingCapKw : 1f;
                _rig.ApplyStatusTints(sheet.mechRefusals, sheet.airStarved, heatRatio, ew.Running, 0f);
            }
            UpdateContactShadow();
            UpdateStatusRing(in sheet);
        }

        private static void RenderIsolated()
        {
            if (_cam == null) return;
            var prevMode = RenderSettings.defaultReflectionMode;
            var prevTex  = RenderSettings.customReflectionTexture;
            float prevInt = RenderSettings.reflectionIntensity;
            try
            {
                if (_studioCubemap != null)
                {
                    RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
                    RenderSettings.customReflectionTexture = _studioCubemap;
                    RenderSettings.reflectionIntensity = 0.88f;
                }
                _cam.Render();
            }
            finally
            {
                RenderSettings.defaultReflectionMode = prevMode;
                RenderSettings.customReflectionTexture = prevTex;
                RenderSettings.reflectionIntensity = prevInt;
            }
        }

        private static void TickPreview()
        {
            if (_cam == null || _boundEngine == null || _activeImage == null || _activeImage.panel == null)
                return;

            double now = Time.realtimeSinceStartupAsDouble;
            float dt = Mathf.Clamp((float)(now - _lastTickTime), 0.0f, 0.1f);
            _lastTickTime = now;

            if (_dragMode != 0)
            {
                var mouse = UnityEngine.InputSystem.Mouse.current;
                if (mouse != null)
                {
                    bool held = _dragMode == 1
                        ? mouse.leftButton.isPressed
                        : (mouse.rightButton.isPressed || mouse.middleButton.isPressed);
                    if (!held)
                    {
                        _dragMode = 0;
                    }
                    else
                    {
                        Vector2 cur = mouse.position.ReadValue();
                        Vector2 d = cur - _lastScreenPos;
                        _lastScreenPos = cur;
                        if (d.sqrMagnitude > 0.01f) ApplyDragDelta(d);
                    }
                }
            }

            if (_frameEl != null && _frameEl.resolvedStyle.width > 120f && _frameEl.resolvedStyle.height > 120f)
            {
                int w = Mathf.RoundToInt(_frameEl.resolvedStyle.width);
                int h = Mathf.RoundToInt(_frameEl.resolvedStyle.height);
                // Avoid redundant initial MSAA RT reallocations unless viewport size meaningfully changed
                if (Mathf.Abs(w - _rtW) > 64 || Mathf.Abs(h - _rtH) > 64)
                {
                    if (_pendingW != w || _pendingH != h) { _pendingW = w; _pendingH = h; _resizeSettleAccum = 0f; }
                    else
                    {
                        _resizeSettleAccum += dt;
                        if (_resizeSettleAccum >= 0.14f) EnsureRtSize(w, h);
                    }
                }
            }

            if (_autoRotate && _dragMode == 0)
            {
                _yaw += dt * 14f;
                if (_yaw > 360f) _yaw -= 360f;
            }

            float targetExp = _exploded ? 1f : 0f;
            if (Mathf.Abs(_explodeCur - targetExp) > 0.004f)
                _explodeCur = Mathf.MoveTowards(_explodeCur, targetExp, dt * 3.0f);

            float desiredDist = Mathf.Clamp(_targetDist + _explodeCur * 0.72f, 1.65f, 6.2f);
            _dist = Mathf.Lerp(_dist, desiredDist, 1f - Mathf.Exp(-dt * 12f));

            if (_rig != null)
            {
                var sheet = _boundEngine.LastSheet;
                _rig.SetExplode(_explodeCur);
                _rig.StepAnimation(dt, sheet.peakRpm, _boundEngine.Running);
                float heatRatio = sheet.coolingCapKw > 1f ? sheet.heatRejectionKw / sheet.coolingCapKw : 1f;
                _rig.ApplyStatusTints(sheet.mechRefusals, sheet.airStarved, heatRatio, _boundEngine.Running, dt);
                UpdateContactShadow();
                UpdateStatusRing(in sheet);
            }

            ApplyCamera();
            RenderIsolated();
            _activeImage.MarkDirtyRepaint();
        }

        private static void ApplyCamera()
        {
            if (_cam == null || _studioRoot == null) return;
            float liftTrack = _rig != null ? _rig.LiftY * 0.62f : 0f;
            Quaternion rot = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 target = _panOffset + new Vector3(0f, 0.06f + liftTrack, 0f);
            _cam.transform.localPosition = target + rot * new Vector3(0f, 0f, -_dist);
            _cam.transform.LookAt(_studioRoot.transform.TransformPoint(target));
        }
    }
}
