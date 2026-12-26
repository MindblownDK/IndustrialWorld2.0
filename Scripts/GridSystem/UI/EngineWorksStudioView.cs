// Assets/Scripts/VoxelEngine/GridSystem/UI/EngineWorksStudioView.cs
//
// Isolated 3D RenderTexture preview studio for EngineWorksPanel (18.48.1).
// Uses a dedicated transparent drag-surface with proper UI Toolkit pointer
// capture so hold-and-drag orbit/pan is smooth and uninterrupted. Zero Update()
// loops: preview animation/render runs strictly via UI Toolkit schedule while
// the panel is attached, and all GPU/scene resources dispose cleanly on close.

using UnityEngine;
using UnityEngine.UIElements;
using VoxelEngine.Maritime;

namespace VoxelEngine.GridSystem.UI
{
    public static class EngineWorksStudioView
    {
        private const int PreviewLayer = 31;
        private static readonly Vector3 StudioOrigin = new(0f, -640f, 0f);
        private const int RtWidth = 768;
        private const int RtHeight = 540;

        // Camera state preserved cleanly across dial clicks
        private static float _yaw = 36f;
        private static float _pitch = 20f;
        private static float _dist = 2.95f;
        private static float _targetDist = 2.95f;
        private static Vector2 _pan = Vector2.zero;
        private static bool _autoRotate = true;
        private static bool _exploded;
        private static float _explodeCur;

        private static GameObject _studioRoot;
        private static Camera _cam;
        private static RenderTexture _rt;
        private static Material _deckMat, _rimMat, _ringMat;
        private static Transform _modelPivot;
        private static EngineWorksRig _rig;
        private static EngineWorksSpec _lastSpec;
        private static bool _hasSpec;
        private static int _lastDetachFrame = -1;
        private static int _sessionToken;
        private static GridEngineWorks _boundEngine;
        private static Image _activeImage;
        private static VisualElement _dragSurface;
        private static Label _diagLabel;
        private static VisualElement _diagChip;
        private static IVisualElementScheduledItem _tickItem;
        private static bool _orbiting;
        private static bool _panning;
        private static Vector2 _lastPointer;
        private static double _lastTickTime;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            TeardownNow();
            _yaw = 36f; _pitch = 20f; _dist = 2.95f; _targetDist = 2.95f; _pan = Vector2.zero;
            _autoRotate = true; _exploded = false; _explodeCur = 0f;
            _hasSpec = false;
        }

        public static VisualElement CreateViewport(GridEngineWorks ew)
        {
            _boundEngine = ew;
            EnsureStudio();
            SyncEngine(ew);

            var frame = new VisualElement();
            frame.style.flexGrow = 1;
            frame.style.backgroundColor = new Color(0.055f, 0.068f, 0.088f, 1f);
            frame.style.borderTopWidth = 1; frame.style.borderBottomWidth = 1;
            frame.style.borderLeftWidth = 1; frame.style.borderRightWidth = 1;
            Color bd = new Color(0.20f, 0.27f, 0.36f, 0.95f);
            frame.style.borderTopColor = bd; frame.style.borderBottomColor = bd;
            frame.style.borderLeftColor = bd; frame.style.borderRightColor = bd;
            frame.style.borderTopLeftRadius = 6; frame.style.borderTopRightRadius = 6;
            frame.style.borderBottomLeftRadius = 6; frame.style.borderBottomRightRadius = 6;
            frame.style.overflow = Overflow.Hidden;
            frame.style.position = Position.Relative;

            // Rendered 3D viewport image (PickingMode.Ignore so dragSurface gets clean input)
            var img = new Image { image = _rt, scaleMode = ScaleMode.ScaleAndCrop };
            img.pickingMode = PickingMode.Ignore;
            img.style.flexGrow = 1;
            img.style.width = new Length(100f, LengthUnit.Percent);
            img.style.height = new Length(100f, LengthUnit.Percent);
            frame.Add(img);
            _activeImage = img;

            // Dedicated transparent drag surface sitting ABOVE the Image and BELOW buttons
            var drag = new VisualElement { name = "EngineWorksDragSurface" };
            drag.pickingMode = PickingMode.Position;
            drag.style.position = Position.Absolute;
            drag.style.left = 0; drag.style.top = 0; drag.style.right = 0; drag.style.bottom = 0;
            drag.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 0) { _orbiting = true; _panning = false; _autoRotate = false; }
                else if (evt.button == 1 || evt.button == 2) { _panning = true; _orbiting = false; }
                else return;
                _lastPointer = evt.localPosition;
                drag.CapturePointer(evt.pointerId);
                evt.StopPropagation();
            });
            drag.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!drag.HasPointerCapture(evt.pointerId)) return;
                bool lmb = (evt.pressedButtons & 1) != 0;
                bool rmbOrMmb = (evt.pressedButtons & 6) != 0;
                if (!lmb && !rmbOrMmb)
                {
                    _orbiting = false; _panning = false;
                    drag.ReleasePointer(evt.pointerId);
                    return;
                }
                Vector2 cur = evt.localPosition;
                Vector2 d = cur - _lastPointer;
                _lastPointer = cur;
                if (_orbiting && lmb)
                {
                    _yaw += d.x * 0.42f;
                    _pitch = Mathf.Clamp(_pitch - d.y * 0.34f, -16f, 74f);
                }
                else if (_panning && rmbOrMmb)
                {
                    _pan.x = Mathf.Clamp(_pan.x - d.x * 0.0028f * _dist, -1.0f, 1.0f);
                    _pan.y = Mathf.Clamp(_pan.y + d.y * 0.0028f * _dist, -0.75f, 0.85f);
                }
                ApplyCamera();
                evt.StopPropagation();
            });
            drag.RegisterCallback<PointerUpEvent>(evt =>
            {
                _orbiting = false; _panning = false;
                if (drag.HasPointerCapture(evt.pointerId)) drag.ReleasePointer(evt.pointerId);
                evt.StopPropagation();
            });
            drag.RegisterCallback<PointerCaptureOutEvent>(_ => { _orbiting = false; _panning = false; });
            drag.RegisterCallback<WheelEvent>(evt =>
            {
                _targetDist = Mathf.Clamp(_targetDist + evt.delta.y * 0.085f, 1.75f, 5.8f);
                evt.StopPropagation();
            });
            frame.Add(drag);
            _dragSurface = drag;

            // Top-left title pill plate
            string layoutNote = GridEngineWorks.GetLayoutNote(ew.Spec.config, ew.Spec.cylinders);
            var badge = MakePill(
                $"{ew.Spec.config.ToString().ToUpperInvariant()} · {layoutNote} · {GridEngineWorks.Fmt(ew.LastSheet.displacementL, "0.#")} L",
                new Color(0.88f, 0.94f, 1.0f));
            badge.style.left = 10; badge.style.top = 10;
            frame.Add(badge);

            // Top-right diagnostic chip (visible only when a fault is active)
            _diagChip = new VisualElement();
            _diagChip.pickingMode = PickingMode.Ignore;
            _diagChip.style.position = Position.Absolute;
            _diagChip.style.right = 10; _diagChip.style.top = 10;
            _diagChip.style.maxWidth = new Length(54f, LengthUnit.Percent);
            _diagChip.style.paddingLeft = 9; _diagChip.style.paddingRight = 9;
            _diagChip.style.paddingTop = 4; _diagChip.style.paddingBottom = 4;
            _diagChip.style.backgroundColor = new Color(0.18f, 0.07f, 0.06f, 0.88f);
            _diagChip.style.borderLeftWidth = 3;
            _diagChip.style.borderLeftColor = new Color(1.0f, 0.42f, 0.22f);
            _diagChip.style.borderTopLeftRadius = 4; _diagChip.style.borderTopRightRadius = 4;
            _diagChip.style.borderBottomLeftRadius = 4; _diagChip.style.borderBottomRightRadius = 4;
            _diagLabel = new Label();
            _diagLabel.pickingMode = PickingMode.Ignore;
            _diagLabel.style.fontSize = 10;
            _diagLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            _diagLabel.style.color = new Color(1.0f, 0.84f, 0.72f);
            _diagLabel.style.whiteSpace = WhiteSpace.Normal;
            _diagChip.Add(_diagLabel);
            frame.Add(_diagChip);
            UpdateDiagChip(ew);

            // Bottom-left control hint pill plate
            var hint = MakePill("L-Drag Orbit · R/M-Drag Pan · Scroll Zoom", new Color(0.80f, 0.86f, 0.92f));
            hint.style.left = 10; hint.style.bottom = 10;
            hint.style.fontSize = 10;
            hint.style.unityFontStyleAndWeight = FontStyle.Normal;
            frame.Add(hint);

            // Bottom-right camera toolbar (mutates labels in-place — NEVER rebuilds viewport!)
            var bar = new VisualElement();
            bar.style.position = Position.Absolute;
            bar.style.right = 10; bar.style.bottom = 8;
            bar.style.flexDirection = FlexDirection.Row;

            Button ToolBtn(string text, bool active, System.Action<Button> act)
            {
                var b = new Button { text = text };
                b.clicked += () => act(b);
                b.style.fontSize = 10;
                b.style.unityFontStyleAndWeight = FontStyle.Bold;
                b.style.height = 24;
                b.style.paddingLeft = 9; b.style.paddingRight = 9;
                b.style.marginLeft = 5; b.style.marginTop = 0; b.style.marginBottom = 0;
                b.style.borderTopLeftRadius = 4; b.style.borderTopRightRadius = 4;
                b.style.borderBottomLeftRadius = 4; b.style.borderBottomRightRadius = 4;
                b.style.borderTopWidth = 1; b.style.borderBottomWidth = 1;
                b.style.borderLeftWidth = 1; b.style.borderRightWidth = 1;
                StyleToolBtn(b, active);
                return b;
            }

            bar.Add(ToolBtn("Reset View", false, _ =>
            {
                _yaw = 36f; _pitch = 20f;
                _targetDist = _rig != null ? Mathf.Max(2.6f, _rig.BoundsRadius * 2.25f) : 2.95f;
                _pan = Vector2.zero;
                ApplyCamera();
            }));
            bar.Add(ToolBtn(_autoRotate ? "Auto-Spin: ON" : "Auto-Spin", _autoRotate, btn =>
            {
                _autoRotate = !_autoRotate;
                btn.text = _autoRotate ? "Auto-Spin: ON" : "Auto-Spin";
                StyleToolBtn(btn, _autoRotate);
            }));
            bar.Add(ToolBtn(_exploded ? "Assembled" : "Exploded", _exploded, btn =>
            {
                _exploded = !_exploded;
                btn.text = _exploded ? "Assembled" : "Exploded";
                StyleToolBtn(btn, _exploded);
            }));
            frame.Add(bar);

            int myToken = ++_sessionToken;
            _lastTickTime = Time.realtimeSinceStartupAsDouble;
            _tickItem?.Pause();
            _tickItem = frame.schedule.Execute(TickPreview).Every(33);

            frame.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                _orbiting = false; _panning = false;
                _lastDetachFrame = Time.frameCount;
                _tickItem?.Pause();
                VoxelEngine.UI.GameUIController.Instance?.StartCoroutine(DelayedTeardown(myToken));
            });

            ApplyCamera();
            if (_cam != null) _cam.Render();
            return frame;
        }

        private static Label MakePill(string text, Color fg)
        {
            var l = new Label(text);
            l.pickingMode = PickingMode.Ignore;
            l.style.position = Position.Absolute;
            l.style.paddingLeft = 9; l.style.paddingRight = 9;
            l.style.paddingTop = 4; l.style.paddingBottom = 4;
            l.style.fontSize = 11;
            l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.color = fg;
            l.style.backgroundColor = new Color(0.04f, 0.06f, 0.09f, 0.84f);
            l.style.borderTopLeftRadius = 4; l.style.borderTopRightRadius = 4;
            l.style.borderBottomLeftRadius = 4; l.style.borderBottomRightRadius = 4;
            return l;
        }

        private static void StyleToolBtn(Button b, bool active)
        {
            Color border = active ? new Color(0.28f, 0.78f, 0.94f) : new Color(0.26f, 0.34f, 0.44f);
            b.style.borderTopColor = border; b.style.borderBottomColor = border;
            b.style.borderLeftColor = border; b.style.borderRightColor = border;
            b.style.backgroundColor = active ? new Color(0.11f, 0.34f, 0.46f, 0.95f) : new Color(0.06f, 0.09f, 0.14f, 0.90f);
            b.style.color = active ? Color.white : new Color(0.84f, 0.90f, 0.96f);
        }

        private static void UpdateDiagChip(GridEngineWorks ew)
        {
            if (_diagChip == null || _diagLabel == null || ew == null) return;
            var r = ew.LastSheet.refusals;
            if (r == EngineRefusalFlags.None)
            {
                _diagChip.style.display = DisplayStyle.None;
                return;
            }
            string msg = (r & EngineRefusalFlags.KnockLimitExceeded) != 0
                ? "HEADS: Compression exceeds fuel knock limit"
                : (r & EngineRefusalFlags.AirStarved) != 0
                ? "INTAKE: No ambient air — open side or allow room air"
                : (r & EngineRefusalFlags.IntakeOversized) != 0
                ? "INTAKE: Plenum larger than block volume"
                : "COOLING: Heat rejection exceeds cooling capacity";
            _diagLabel.text = msg;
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
            _tickItem?.Pause();
            _tickItem = null;
            _activeImage = null;
            _dragSurface = null;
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

            if (_rt != null)
            {
                _rt.Release();
                Object.Destroy(_rt);
                _rt = null;
            }
            if (_deckMat != null) { Object.Destroy(_deckMat); _deckMat = null; }
            if (_rimMat != null)  { Object.Destroy(_rimMat); _rimMat = null; }
            if (_ringMat != null) { Object.Destroy(_ringMat); _ringMat = null; }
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

            var sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            _deckMat = MakeStudioMat(sh, new Color(0.11f, 0.13f, 0.16f), 0.35f, 0.28f, null);
            _ringMat = MakeStudioMat(sh, new Color(0.18f, 0.22f, 0.27f), 0.72f, 0.46f, null);
            // Thin subtle slate-cyan hairline ring (zero glare blowout!)
            _rimMat = MakeStudioMat(sh, new Color(0.20f, 0.56f, 0.68f), 0.20f, 0.45f,
                new Color(0.08f, 0.28f, 0.36f));

            // Compact dark matte gunmetal pedestal (fits neatly in lower center)
            var deck = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            deck.layer = PreviewLayer;
            var dc = deck.GetComponent<Collider>(); if (dc != null) Object.Destroy(dc);
            deck.transform.SetParent(_studioRoot.transform, false);
            deck.transform.localPosition = new Vector3(0f, -0.44f, 0f);
            deck.transform.localScale = new Vector3(1.92f, 0.042f, 1.92f);
            deck.GetComponent<Renderer>().sharedMaterial = _deckMat;

            var collar = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            collar.layer = PreviewLayer;
            var cc = collar.GetComponent<Collider>(); if (cc != null) Object.Destroy(cc);
            collar.transform.SetParent(_studioRoot.transform, false);
            collar.transform.localPosition = new Vector3(0f, -0.482f, 0f);
            collar.transform.localScale = new Vector3(2.04f, 0.018f, 2.04f);
            collar.GetComponent<Renderer>().sharedMaterial = _ringMat;

            var rim = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            rim.layer = PreviewLayer;
            var rc = rim.GetComponent<Collider>(); if (rc != null) Object.Destroy(rc);
            rim.transform.SetParent(_studioRoot.transform, false);
            rim.transform.localPosition = new Vector3(0f, -0.493f, 0f);
            rim.transform.localScale = new Vector3(2.08f, 0.008f, 2.08f);
            rim.GetComponent<Renderer>().sharedMaterial = _rimMat;

            // Balanced 3-point warm-key / soft-fill / cool-rim studio lighting
            AddPointLight("KeyLight", new Vector3(3.4f, 3.2f, -2.8f), new Color(1.0f, 0.92f, 0.82f), 22f, 12f);
            AddPointLight("FillLight", new Vector3(-3.2f, 1.6f, -2.0f), new Color(0.58f, 0.72f, 0.94f), 11f, 11f);
            AddPointLight("RimLight", new Vector3(-0.8f, 2.6f, 3.4f), new Color(0.45f, 0.78f, 0.96f), 16f, 12f);

            var camGo = new GameObject("PreviewCamera") { layer = PreviewLayer };
            camGo.transform.SetParent(_studioRoot.transform, false);
            _cam = camGo.AddComponent<Camera>();
            _cam.enabled = false;
            _cam.targetTexture = _rt;
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = new Color(0.062f, 0.074f, 0.096f, 1f);
            _cam.fieldOfView = 35f;
            _cam.nearClipPlane = 0.1f;
            _cam.farClipPlane = 16f;
            _cam.cullingMask = 1 << PreviewLayer;
        }

        private static Material MakeStudioMat(Shader sh, Color c, float metallic, float smoothness, Color? emit)
        {
            var m = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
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
                _rig = EngineWorksMeshBuilder.Build(in spec, in sheet, ew.Running, _explodeCur, _modelPivot, PreviewLayer, 1f);
                _lastSpec = spec;
                _hasSpec = true;
                _targetDist = Mathf.Max(2.55f, _rig.BoundsRadius * 2.15f);
            }
            else
            {
                float heatRatio = sheet.coolingCapKw > 1f ? sheet.heatRejectionKw / sheet.coolingCapKw : 1f;
                _rig.ApplyStatusTints(sheet.refusals, heatRatio, ew.Running, 0f);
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
                _yaw += dt * 14f;
                if (_yaw > 360f) _yaw -= 360f;
            }

            float targetExp = _exploded ? 1f : 0f;
            if (Mathf.Abs(_explodeCur - targetExp) > 0.004f)
                _explodeCur = Mathf.MoveTowards(_explodeCur, targetExp, dt * 2.9f); // ~0.35s smooth ease

            // Smooth damped zoom + automatic gentle pull-back during exploded view
            float desiredDist = Mathf.Clamp(_targetDist + _explodeCur * 0.85f, 1.75f, 6.4f);
            _dist = Mathf.Lerp(_dist, desiredDist, 1f - Mathf.Exp(-dt * 12f));

            if (_rig != null)
            {
                var sheet = _boundEngine.LastSheet;
                _rig.SetExplode(_explodeCur);
                _rig.StepAnimation(dt, sheet.peakRpm, _boundEngine.Running);
                float heatRatio = sheet.coolingCapKw > 1f ? sheet.heatRejectionKw / sheet.coolingCapKw : 1f;
                _rig.ApplyStatusTints(sheet.refusals, heatRatio, _boundEngine.Running, dt);
            }

            ApplyCamera();
            _cam.Render();
            _activeImage.MarkDirtyRepaint();
        }

        private static void ApplyCamera()
        {
            if (_cam == null) return;
            Quaternion rot = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 target = new Vector3(_pan.x, _pan.y + 0.08f, 0f);
            _cam.transform.localPosition = target + rot * new Vector3(0f, 0f, -_dist);
            _cam.transform.LookAt(_studioRoot.transform.TransformPoint(target));
        }
    }
}
