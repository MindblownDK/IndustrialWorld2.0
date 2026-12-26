// Assets/Scripts/VoxelEngine/GridSystem/UI/EngineWorksStudioView.cs
//
// Isolated 3D RenderTexture preview studio for EngineWorksPanel (18.48.0).
// Features 3-point industrial lighting, subtle turntable base + rim glow,
// orbit / zoom / pan input, Reset View, Auto-Rotate, and Exploded/Cutaway.
// Zero Update() loops: animation and rendering run via UI Toolkit schedule
// strictly while the panel is attached, and all GPU/scene resources tear down
// cleanly when the panel closes (while preserving camera state across dial
// rebuilds from RefreshCurrentPanel).

using UnityEngine;
using UnityEngine.UIElements;
using VoxelEngine.Maritime;

namespace VoxelEngine.GridSystem.UI
{
    public static class EngineWorksStudioView
    {
        private const int PreviewLayer = 31;
        private static readonly Vector3 StudioOrigin = new(0f, -640f, 0f);
        private const int RtWidth = 640;
        private const int RtHeight = 460;

        // Preserved across dial-triggered panel rebuilds
        private static float _yaw = 34f;
        private static float _pitch = 22f;
        private static float _dist = 2.65f;
        private static Vector2 _pan = Vector2.zero;
        private static bool _autoRotate = true;
        private static bool _exploded;
        private static float _explodeCur;

        private static GameObject _studioRoot;
        private static Camera _cam;
        private static RenderTexture _rt;
        private static Material _deckMat;
        private static Material _rimMat;
        private static Transform _modelPivot;
        private static EngineWorksRig _rig;
        private static EngineWorksSpec _lastSpec;
        private static bool _hasSpec;
        private static int _lastDetachFrame = -1;
        private static int _sessionToken;
        private static GridEngineWorks _boundEngine;
        private static Image _activeImage;
        private static IVisualElementScheduledItem _tickItem;
        private static bool _orbiting;
        private static bool _panning;
        private static Vector2 _lastMouse;
        private static double _lastTickTime;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            TeardownNow();
            _yaw = 34f; _pitch = 22f; _dist = 2.65f; _pan = Vector2.zero;
            _autoRotate = true; _exploded = false; _explodeCur = 0f;
            _hasSpec = false;
        }

        public static VisualElement CreateViewport(GridEngineWorks ew, System.Action onStateChanged = null)
        {
            _boundEngine = ew;
            EnsureStudio();
            SyncEngine(ew);

            var frame = new VisualElement();
            frame.style.flexGrow = 1;
            frame.style.backgroundColor = new Color(0.05f, 0.065f, 0.09f, 1f);
            frame.style.borderTopWidth = 1;
            frame.style.borderBottomWidth = 1;
            frame.style.borderLeftWidth = 1;
            frame.style.borderRightWidth = 1;
            frame.style.borderTopColor = new Color(0.18f, 0.25f, 0.34f, 0.9f);
            frame.style.borderBottomColor = new Color(0.18f, 0.25f, 0.34f, 0.9f);
            frame.style.borderLeftColor = new Color(0.18f, 0.25f, 0.34f, 0.9f);
            frame.style.borderRightColor = new Color(0.18f, 0.25f, 0.34f, 0.9f);
            frame.style.borderTopLeftRadius = 6;
            frame.style.borderTopRightRadius = 6;
            frame.style.borderBottomLeftRadius = 6;
            frame.style.borderBottomRightRadius = 6;
            frame.style.overflow = Overflow.Hidden;
            frame.style.position = Position.Relative;

            var img = new Image { image = _rt, scaleMode = ScaleMode.ScaleAndCrop };
            img.style.flexGrow = 1;
            img.style.width = new Length(100f, LengthUnit.Percent);
            img.style.height = new Length(100f, LengthUnit.Percent);
            frame.Add(img);
            _activeImage = img;

            // Top-left viewport badge
            var badge = new Label($"{ew.Spec.config.ToString().ToUpperInvariant()} · {ew.Spec.cylinders} CYL · {ew.LastSheet.displacementL.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} L");
            badge.pickingMode = PickingMode.Ignore;
            badge.style.position = Position.Absolute;
            badge.style.left = 10;
            badge.style.top = 8;
            badge.style.paddingLeft = 8;
            badge.style.paddingRight = 8;
            badge.style.paddingTop = 3;
            badge.style.paddingBottom = 3;
            badge.style.fontSize = 10;
            badge.style.unityFontStyleAndWeight = FontStyle.Bold;
            badge.style.color = new Color(0.84f, 0.92f, 1.0f);
            badge.style.backgroundColor = new Color(0.05f, 0.08f, 0.12f, 0.78f);
            badge.style.borderTopLeftRadius = 3;
            badge.style.borderTopRightRadius = 3;
            badge.style.borderBottomLeftRadius = 3;
            badge.style.borderBottomRightRadius = 3;
            frame.Add(badge);

            // Bottom subtle hint
            var hint = new Label("L-Drag Orbit · R/M-Drag Pan · Scroll Zoom");
            hint.pickingMode = PickingMode.Ignore;
            hint.style.position = Position.Absolute;
            hint.style.left = 10;
            hint.style.bottom = 8;
            hint.style.fontSize = 10;
            hint.style.color = new Color(0.62f, 0.70f, 0.78f, 0.85f);
            frame.Add(hint);

            // Pointer orbit/pan/zoom
            img.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 0) { _orbiting = true; _lastMouse = evt.position; img.CapturePointer(evt.pointerId); }
                else if (evt.button == 1 || evt.button == 2) { _panning = true; _lastMouse = evt.position; img.CapturePointer(evt.pointerId); }
            });
            img.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!_orbiting && !_panning) return;
                Vector2 d = (Vector2)evt.position - _lastMouse;
                _lastMouse = evt.position;
                if (_orbiting)
                {
                    _autoRotate = false;
                    _yaw += d.x * 0.45f;
                    _pitch = Mathf.Clamp(_pitch - d.y * 0.35f, -18f, 76f);
                }
                else if (_panning)
                {
                    _pan.x = Mathf.Clamp(_pan.x - d.x * 0.003f * _dist, -0.95f, 0.95f);
                    _pan.y = Mathf.Clamp(_pan.y + d.y * 0.003f * _dist, -0.65f, 0.85f);
                }
                ApplyCamera();
                evt.StopPropagation();
            });
            img.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button == 0) _orbiting = false;
                if (evt.button == 1 || evt.button == 2) _panning = false;
                if (img.HasPointerCapture(evt.pointerId)) img.ReleasePointer(evt.pointerId);
            });
            img.RegisterCallback<WheelEvent>(evt =>
            {
                _dist = Mathf.Clamp(_dist + evt.delta.y * 0.08f, 1.55f, 5.4f);
                ApplyCamera();
                evt.StopPropagation();
            });

            // Toolbar overlay bar (bottom-right)
            var bar = new VisualElement();
            bar.style.position = Position.Absolute;
            bar.style.right = 8;
            bar.style.bottom = 6;
            bar.style.flexDirection = FlexDirection.Row;

            Button ToolBtn(string text, bool active, System.Action act)
            {
                var b = new Button(act) { text = text };
                b.style.fontSize = 10;
                b.style.height = 22;
                b.style.paddingLeft = 8;
                b.style.paddingRight = 8;
                b.style.marginLeft = 4;
                b.style.marginTop = 0;
                b.style.marginBottom = 0;
                b.style.borderTopLeftRadius = 3;
                b.style.borderTopRightRadius = 3;
                b.style.borderBottomLeftRadius = 3;
                b.style.borderBottomRightRadius = 3;
                b.style.borderTopWidth = 1;
                b.style.borderBottomWidth = 1;
                b.style.borderLeftWidth = 1;
                b.style.borderRightWidth = 1;
                b.style.borderTopColor = active ? new Color(0.22f, 0.78f, 0.92f) : new Color(0.24f, 0.30f, 0.38f);
                b.style.borderBottomColor = b.style.borderTopColor;
                b.style.borderLeftColor = b.style.borderTopColor;
                b.style.borderRightColor = b.style.borderTopColor;
                b.style.backgroundColor = active ? new Color(0.11f, 0.34f, 0.44f, 0.95f) : new Color(0.08f, 0.11f, 0.16f, 0.88f);
                b.style.color = active ? Color.white : new Color(0.76f, 0.83f, 0.90f);
                return b;
            }

            bar.Add(ToolBtn("Reset View", false, () =>
            {
                _yaw = 34f; _pitch = 22f; _dist = _rig != null ? Mathf.Max(2.2f, _rig.BoundsRadius * 1.95f) : 2.65f;
                _pan = Vector2.zero;
                ApplyCamera();
            }));
            bar.Add(ToolBtn(_autoRotate ? "Auto-Spin: ON" : "Auto-Spin", _autoRotate, () =>
            {
                _autoRotate = !_autoRotate;
                onStateChanged?.Invoke();
            }));
            bar.Add(ToolBtn(_exploded ? "Assembled" : "Exploded", _exploded, () =>
            {
                _exploded = !_exploded;
                onStateChanged?.Invoke();
            }));
            frame.Add(bar);

            int myToken = ++_sessionToken;
            _lastTickTime = Time.realtimeSinceStartupAsDouble;
            _tickItem?.Pause();
            _tickItem = frame.schedule.Execute(TickPreview).Every(33);

            frame.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                _orbiting = false;
                _panning = false;
                _lastDetachFrame = Time.frameCount;
                _tickItem?.Pause();
                // Defer teardown by 1 frame so RefreshCurrentPanel() dial clicks keep orbit/state intact.
                VoxelEngine.UI.GameUIController.Instance?.StartCoroutine(DelayedTeardown(myToken));
            });

            // Immediate first render so frame 0 is never blank
            ApplyCamera();
            if (_cam != null) _cam.Render();
            return frame;
        }

        private static System.Collections.IEnumerator DelayedTeardown(int token)
        {
            yield return null;
            if (token == _sessionToken && Time.frameCount > _lastDetachFrame)
                TeardownNow();
        }

        public static void TeardownNow()
        {
            _tickItem?.Pause();
            _tickItem = null;
            _activeImage = null;
            _boundEngine = null;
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

            if (_rt != null)
            {
                _rt.Release();
                Object.Destroy(_rt);
                _rt = null;
            }
            if (_deckMat != null) { Object.Destroy(_deckMat); _deckMat = null; }
            if (_rimMat != null) { Object.Destroy(_rimMat); _rimMat = null; }
        }

        private static void EnsureStudio()
        {
            if (_studioRoot != null && _rt != null && _cam != null) return;
            TeardownNow();

            _rt = new RenderTexture(RtWidth, RtHeight, 24, RenderTextureFormat.ARGB32)
            {
                name = "EngineWorksPreviewRT",
                antiAliasing = 2,
                hideFlags = HideFlags.HideAndDontSave,
            };
            _rt.Create();

            _studioRoot = new GameObject("EngineWorksPreviewStudio") { hideFlags = HideFlags.HideAndDontSave };
            _studioRoot.transform.position = StudioOrigin;
            _studioRoot.layer = PreviewLayer;

            _modelPivot = new GameObject("ModelPivot").transform;
            _modelPivot.gameObject.layer = PreviewLayer;
            _modelPivot.SetParent(_studioRoot.transform, false);

            // Subtle industrial turntable base + glowing cyan rim ring
            var sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            _deckMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            SetCol(_deckMat, new Color(0.11f, 0.14f, 0.18f));
            _rimMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            SetCol(_rimMat, new Color(0.16f, 0.72f, 0.88f));
            if (_rimMat.HasProperty("_EmissionColor"))
            {
                _rimMat.EnableKeyword("_EMISSION");
                _rimMat.SetColor("_EmissionColor", new Color(0.14f, 0.65f, 0.85f) * 1.15f);
            }

            var deck = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            deck.layer = PreviewLayer;
            var dc = deck.GetComponent<Collider>(); if (dc != null) Object.Destroy(dc);
            deck.transform.SetParent(_studioRoot.transform, false);
            deck.transform.localPosition = new Vector3(0f, -0.46f, 0f);
            deck.transform.localScale = new Vector3(2.45f, 0.055f, 2.45f);
            deck.GetComponent<Renderer>().sharedMaterial = _deckMat;

            var rim = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            rim.layer = PreviewLayer;
            var rc = rim.GetComponent<Collider>(); if (rc != null) Object.Destroy(rc);
            rim.transform.SetParent(_studioRoot.transform, false);
            rim.transform.localPosition = new Vector3(0f, -0.485f, 0f);
            rim.transform.localScale = new Vector3(2.54f, 0.025f, 2.54f);
            rim.GetComponent<Renderer>().sharedMaterial = _rimMat;

            // 3-point studio lighting (isolated strictly to PreviewLayer)
            AddPointLight("KeyLight", new Vector3(3.2f, 3.0f, -2.6f), new Color(1.0f, 0.94f, 0.84f), 26f, 12f);
            AddPointLight("FillLight", new Vector3(-3.0f, 1.8f, -1.8f), new Color(0.55f, 0.74f, 1.0f), 14f, 10f);
            AddPointLight("RimLight", new Vector3(-0.6f, 2.4f, 3.4f), new Color(0.28f, 0.85f, 1.0f), 20f, 12f);

            // Dedicated manual-render camera
            var camGo = new GameObject("PreviewCamera");
            camGo.layer = PreviewLayer;
            camGo.transform.SetParent(_studioRoot.transform, false);
            _cam = camGo.AddComponent<Camera>();
            _cam.enabled = false; // strictly manual Render() while panel is open
            _cam.targetTexture = _rt;
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = new Color(0.055f, 0.072f, 0.102f, 1f);
            _cam.fieldOfView = 36f;
            _cam.nearClipPlane = 0.1f;
            _cam.farClipPlane = 14f;
            _cam.cullingMask = 1 << PreviewLayer;
        }

        private static void SetCol(Material m, Color c)
        {
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        }

        private static void AddPointLight(string name, Vector3 localPos, Color color, float intensity, float range)
        {
            var go = new GameObject(name);
            go.layer = PreviewLayer;
            go.transform.SetParent(_studioRoot.transform, false);
            go.transform.localPosition = localPos;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = color;
            l.intensity = intensity;
            l.range = range;
            l.cullingMask = 1 << PreviewLayer;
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
                if (_rig != null && _rig.Root != null) Object.Destroy(_rig.Root);
                _rig = EngineWorksMeshBuilder.Build(in spec, in sheet, ew.Running, _explodeCur, _modelPivot, PreviewLayer, 1f);
                _lastSpec = spec;
                _hasSpec = true;
            }
            else
            {
                float heatRatio = sheet.coolingCapKw > 1f ? sheet.heatRejectionKw / sheet.coolingCapKw : 1f;
                _rig.ApplyStatusTints(sheet.refusals, heatRatio, ew.Running);
            }
        }

        private static void TickPreview()
        {
            if (_cam == null || _boundEngine == null || _activeImage == null || _activeImage.panel == null)
                return;

            double now = Time.realtimeSinceStartupAsDouble;
            float dt = Mathf.Clamp((float)(now - _lastTickTime), 0.0f, 0.1f);
            _lastTickTime = now;

            if (_autoRotate && !_orbiting)
            {
                _yaw += dt * 16f;
                if (_yaw > 360f) _yaw -= 360f;
            }

            float targetExp = _exploded ? 1f : 0f;
            if (Mathf.Abs(_explodeCur - targetExp) > 0.005f)
                _explodeCur = Mathf.MoveTowards(_explodeCur, targetExp, dt * 4.5f);

            if (_rig != null)
            {
                var sheet = _boundEngine.LastSheet;
                _rig.SetExplode(_explodeCur);
                _rig.StepAnimation(dt, sheet.peakRpm, _boundEngine.Running);
                float heatRatio = sheet.coolingCapKw > 1f ? sheet.heatRejectionKw / sheet.coolingCapKw : 1f;
                _rig.ApplyStatusTints(sheet.refusals, heatRatio, _boundEngine.Running);
            }

            ApplyCamera();
            _cam.Render();
            _activeImage.MarkDirtyRepaint();
        }

        private static void ApplyCamera()
        {
            if (_cam == null) return;
            Quaternion rot = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 target = new Vector3(_pan.x, _pan.y + 0.05f, 0f);
            _cam.transform.localPosition = target + rot * new Vector3(0f, 0f, -_dist);
            _cam.transform.LookAt(_studioRoot.transform.TransformPoint(target));
        }
    }
}
