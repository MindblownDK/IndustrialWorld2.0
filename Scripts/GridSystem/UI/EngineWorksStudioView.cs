// Assets/Scripts/VoxelEngine/GridSystem/UI/EngineWorksStudioView.cs
//
// Isolated AAA 3D RenderTexture preview studio for Engine Works (18.48.3).
// - Camera-basis RMB/MMB pan matching cursor movement identically across both
//   live InputSystem Mouse.current (Y-up) and PointerMoveEvent fallback (Y-down).
// - Smooth vertical target tracking + soft alpha-blended radial contact shadow quad
//   that fades and softens cleanly as the engine lifts during Exploded view.
// - 64-segment bevelled dark-slate dyno plinth with status ring (emerald/amber/coral).
// - Dynamic RenderTexture sizing (<= 1920x1200, 24-bit depth, MSAA 4x).
// - Zero Update() loops; zero per-frame allocations; complete teardown on close.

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

        private static GameObject _studioRoot;
        private static Camera _cam;
        private static RenderTexture _rt;
        private static int _rtW, _rtH;
        private static Material _deckMat, _collarMat, _rimMat, _shadowMat, _backdropMat;
        private static Texture2D _shadowTex;
        private static Mesh _plinthMesh, _collarMesh, _ringMesh;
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
            _yaw = 38f; _pitch = 19f; _dist = 2.75f; _targetDist = 2.75f; _panOffset = Vector3.zero;
            _autoRotate = true; _exploded = false; _explodeCur = 0f;
            _hasSpec = false; _dragMode = 0;
        }

        public static VisualElement CreateViewport(GridEngineWorks ew, System.Action onEnvChanged = null)
        {
            _boundEngine = ew;
            EnsureStudio(960, 640);
            SyncEngine(ew);

            var frame = new VisualElement();
            frame.style.flexGrow = 1;
            frame.style.backgroundColor = new Color(0.043f, 0.055f, 0.078f, 1f);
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
                // Fallback direct delta when Mouse.current is unavailable — invert Y (UI Toolkit is Y-down, Mouse is Y-up)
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
            if (_cam != null) _cam.Render();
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

        /// <summary>d is always in Y-up screen pixels (+X right, +Y up).</summary>
        private static void ApplyDragDelta(Vector2 d)
        {
            if (_dragMode == 1)
            {
                _yaw += d.x * 0.36f;
                _pitch = Mathf.Clamp(_pitch + d.y * 0.28f, -14f, 72f);
            }
            else if (_dragMode == 2)
            {
                // Natural "grab the engine and move it" pan along camera right/up basis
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
            if (_plinthMesh != null)  { Object.Destroy(_plinthMesh); _plinthMesh = null; }
            if (_collarMesh != null)  { Object.Destroy(_collarMesh); _collarMesh = null; }
            if (_ringMesh != null)    { Object.Destroy(_ringMesh); _ringMesh = null; }
            if (_shadowTex != null)   { Object.Destroy(_shadowTex); _shadowTex = null; }
            if (_deckMat != null)     { Object.Destroy(_deckMat); _deckMat = null; }
            if (_collarMat != null)   { Object.Destroy(_collarMat); _collarMat = null; }
            if (_rimMat != null)      { Object.Destroy(_rimMat); _rimMat = null; }
            if (_shadowMat != null)   { Object.Destroy(_shadowMat); _shadowMat = null; }
            if (_backdropMat != null) { Object.Destroy(_backdropMat); _backdropMat = null; }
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
            int aa = SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLES2 ? 1 : 4;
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

        private static Texture2D MakeSoftShadowTexture(int size = 128)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            var px = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float t = Mathf.Clamp01(1f - r);
                    float alpha = t * t * (3f - 2f * t) * t; // smooth radial falloff to zero at rim
                    px[y * size + x] = new Color32(0, 0, 0, (byte)Mathf.Clamp(Mathf.RoundToInt(alpha * 255f), 0, 255));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        private static void EnsureStudio(int initW, int initH)
        {
            if (_studioRoot != null && _cam != null)
            {
                if (_rt == null) EnsureRtSize(initW, initH);
                return;
            }
            TeardownNow();

            _studioRoot = new GameObject("EngineWorksPreviewStudio") { hideFlags = HideFlags.HideAndDontSave };
            _studioRoot.transform.position = StudioOrigin;
            _studioRoot.layer = PreviewLayer;

            _modelPivot = new GameObject("ModelPivot").transform;
            _modelPivot.gameObject.layer = PreviewLayer;
            _modelPivot.SetParent(_studioRoot.transform, false);

            var sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            _deckMat = MakeStudioMat(sh, new Color(0.085f, 0.100f, 0.125f), 0.32f, 0.28f, null);
            _collarMat = MakeStudioMat(sh, new Color(0.145f, 0.170f, 0.205f), 0.72f, 0.50f, null);
            _rimMat = MakeStudioMat(sh, new Color(0.18f, 0.74f, 0.56f), 0.15f, 0.5f, new Color(0.06f, 0.34f, 0.24f));
            _backdropMat = MakeStudioMat(sh, new Color(0.050f, 0.062f, 0.085f), 0.05f, 0.12f, null);

            // Smooth 64-segment bevelled dark-slate dyno plinth (top face sits at PlinthTopY = -0.408f)
            _plinthMesh = EngineWorksMeshBuilder.MakeLatheZ(new[]
            {
                new Vector2(0.95f, -0.044f),
                new Vector2(0.95f, -0.008f),
                new Vector2(0.92f,  0.000f),
            }, 64, true);
            MakeMeshObj("DynoPlinth", _plinthMesh, new Vector3(0f, PlinthTopY, 0f), Quaternion.Euler(-90f, 0f, 0f), _deckMat);

            _collarMesh = EngineWorksMeshBuilder.MakeLatheZ(new[]
            {
                new Vector2(0.985f, -0.068f),
                new Vector2(0.985f, -0.040f),
                new Vector2(0.950f, -0.040f),
            }, 64, true);
            MakeMeshObj("DynoCollar", _collarMesh, new Vector3(0f, PlinthTopY, 0f), Quaternion.Euler(-90f, 0f, 0f), _collarMat);

            _ringMesh = EngineWorksMeshBuilder.MakeLatheZ(new[]
            {
                new Vector2(1.005f, -0.075f),
                new Vector2(1.005f, -0.066f),
                new Vector2(0.984f, -0.066f),
            }, 64, true);
            MakeMeshObj("StatusRing", _ringMesh, new Vector3(0f, PlinthTopY, 0f), Quaternion.Euler(-90f, 0f, 0f), _rimMat);

            // Soft alpha-blended radial contact shadow quad slightly above deck (zero hard edges, zero z-fighting)
            _shadowTex = MakeSoftShadowTexture(128);
            var shadowSh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent") ?? sh;
            _shadowMat = new Material(shadowSh) { hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent };
            _shadowMat.mainTexture = _shadowTex;
            _shadowMat.color = new Color(0f, 0f, 0f, 0.62f);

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

            // Subtle dark cyclorama floor below pedestal
            var floorGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            floorGo.name = "StudioFloor";
            floorGo.layer = PreviewLayer;
            var fc = floorGo.GetComponent<Collider>(); if (fc != null) Object.Destroy(fc);
            floorGo.transform.SetParent(_studioRoot.transform, false);
            floorGo.transform.localPosition = new Vector3(0f, -0.50f, 0f);
            floorGo.transform.localScale = new Vector3(14f, 0.01f, 14f);
            floorGo.GetComponent<Renderer>().sharedMaterial = _backdropMat;

            AddPointLight("KeyLight", new Vector3(3.6f, 3.2f, -2.8f), new Color(1.0f, 0.93f, 0.84f), 24f, 14f);
            AddPointLight("FillLight", new Vector3(-3.4f, 1.8f, -2.2f), new Color(0.56f, 0.72f, 0.96f), 12f, 12f);
            AddPointLight("RimLight", new Vector3(-0.6f, 2.8f, 3.6f), new Color(0.52f, 0.82f, 1.0f), 18f, 14f);

            var camGo = new GameObject("PreviewCamera") { layer = PreviewLayer };
            camGo.transform.SetParent(_studioRoot.transform, false);
            _cam = camGo.AddComponent<Camera>();
            _cam.enabled = false;
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = new Color(0.045f, 0.058f, 0.082f, 1f);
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
            if (_rimMat.HasProperty("_EmissionColor")) _rimMat.SetColor("_EmissionColor", col * 0.42f);
        }

        private static void UpdateContactShadow()
        {
            if (_shadowQuad == null || _shadowMat == null || _rig == null) return;
            float lift01 = Mathf.Clamp01(_rig.LiftY / 0.42f);
            float alpha = Mathf.Lerp(0.64f, 0.22f, lift01);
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
                || _lastSpec.config != spec.config
                || _lastSpec.cylinders != spec.cylinders
                || _lastSpec.boreStroke != spec.boreStroke
                || Mathf.Abs(_lastSpec.intakeLitres - spec.intakeLitres) > 0.05f
                || _lastSpec.cooling != spec.cooling;

            if (rebuild)
            {
                _rig?.Dispose();
                _rig = EngineWorksMeshBuilder.Build(in spec, in sheet, ew.Running, _explodeCur,
                    _modelPivot, PreviewLayer, 1f, 0f, DeckClearanceY);
                _lastSpec = spec;
                _hasSpec = true;
                _targetDist = Mathf.Max(2.35f, _rig.BoundsRadius * 2.08f);
            }
            else
            {
                float heatRatio = sheet.coolingCapKw > 1f ? sheet.heatRejectionKw / sheet.coolingCapKw : 1f;
                _rig.ApplyStatusTints(sheet.mechRefusals, sheet.airStarved, heatRatio, ew.Running, 0f);
            }
            UpdateContactShadow();
            UpdateStatusRing(in sheet);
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
                if (Mathf.Abs(w - _rtW) > 16 || Mathf.Abs(h - _rtH) > 16)
                {
                    if (_pendingW != w || _pendingH != h) { _pendingW = w; _pendingH = h; _resizeSettleAccum = 0f; }
                    else
                    {
                        _resizeSettleAccum += dt;
                        if (_resizeSettleAccum >= 0.12f) EnsureRtSize(w, h);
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
            _cam.Render();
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
