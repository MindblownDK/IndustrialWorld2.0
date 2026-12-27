// Assets/Scripts/VoxelEngine/UI/LiquidPipeShapeWheel.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║          LIQUID / GAS PIPE SHAPE WHEEL (21.1.1)                   ║
// ║                                                                  ║
// ║  The seven fittings of Fluids/LiquidPipeMeshBuilder on the same   ║
// ║  shared radial dial the energy pipe uses: same open/close key,    ║
// ║  same hover styling, same dirty-checked prompt. The wheel owns    ║
// ║  nothing but the choice - topology still belongs to               ║
// ║  GridLiquidNetwork on a grid and FluidNetworkManager off it.      ║
// ║                                                                  ║
// ║  Still owns V + Scroll length adjustment for the straight pipe,   ║
// ║  exactly as EnergyPipeShapeWheel does.                            ║
// ║                                                                  ║
// ║  21.1.1 - the dial is ticked every frame, including while a block ║
// ║  is up, because the dial pushes its own UIState block when it     ║
// ║  opens: skipping the tick on IsBlocking left an open dial with no ║
// ║  way to close it and no prompt to explain why the world was dead. ║
// ╚══════════════════════════════════════════════════════════════════╝

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using VoxelEngine.Building;
using VoxelEngine.Fluids;
using VoxelEngine.GridSystem;
using VoxelEngine.Items;
using VoxelEngine.Maritime;
using VoxelEngine.Settings;
using InputAction = VoxelEngine.Settings.InputAction;

namespace VoxelEngine.UI
{
    public sealed class LiquidPipeShapeWheel : RadialWheelBase
    {
        /// <summary>How often a missing inventory is looked for again. A world scan every
        /// frame for a player that has not spawned yet is work with no answer.</summary>
        private const float InventoryLookupSeconds = 0.5f;

        private struct VariantDescriptor
        {
            public LiquidPipeVariant Variant;
            public string Title;
            public string Blurb;
        }

        // Order matches LiquidPipeVariant exactly, so the dial reads left to right as
        // straight, the two bends, the two junctions, the termination and the valve.
        private static readonly VariantDescriptor[] Descriptors =
        {
            new VariantDescriptor { Variant = LiquidPipeVariant.Straight,     Title = "STRAIGHT",    Blurb = "Straight run. Hold V and scroll to set 1-5 m." },
            new VariantDescriptor { Variant = LiquidPipeVariant.ElbowRight,   Title = "90 ELBOW",    Blurb = "Ninety-degree horizontal turn to the right." },
            new VariantDescriptor { Variant = LiquidPipeVariant.ElbowUp,      Title = "90 RISER",    Blurb = "Ninety-degree vertical bend going upward." },
            new VariantDescriptor { Variant = LiquidPipeVariant.Tee,          Title = "T-JUNCTION",  Blurb = "Three-way junction: through run plus one side branch." },
            new VariantDescriptor { Variant = LiquidPipeVariant.Cross,        Title = "4-WAY CROSS", Blurb = "Planar four-way cross with a port on every face." },
            new VariantDescriptor { Variant = LiquidPipeVariant.EndCap,       Title = "END-CAP",     Blurb = "Bolted termination: one port, machined closed cap." },
            new VariantDescriptor { Variant = LiquidPipeVariant.ValveCoupler, Title = "GATE VALVE", Blurb = "Inline pressurized valve with shutoff handwheel and flow window." },
            new VariantDescriptor { Variant = LiquidPipeVariant.FlowGauge,   Title = "FLOW GAUGE",  Blurb = "Inline dial gauge: live pressure in bar and flow in litres per second." }
        };

        private Inventory _inventory;
        private VisualElement _host;
        private float _nextInventoryLookup;

        private void Awake()
        {
            _wheel.ResolveHost = ResolveHost;
            _wheel.BuildOptions = FillOptions;
            _wheel.ConfirmOption = Confirm;
            _wheel.GroupLabel = "PIPE FITTING";
            _wheel.IdleTitle = "KEEP CURRENT";
            _wheel.IdleDescription = "Release in the centre to leave the fitting as it is";
            _wheel.IdleIcon = MachineShapeIcons.Cancel;
        }

        private void Start()
        {
            _inventory = GetComponentInParent<Inventory>();
            if (_inventory == null) _inventory = FindAnyObjectByType<Inventory>();
        }

        private void OnDisable() => DisposeWheel();
        private void OnDestroy() => DisposeWheel();

        private void Update()
        {
            // Lazily resolved and retried, so a wheel that woke before the player did still
            // finds its inventory - but at a human rate, not once per frame forever.
            if (_inventory == null && Time.unscaledTime >= _nextInventoryLookup)
            {
                _nextInventoryLookup = Time.unscaledTime + InventoryLookupSeconds;
                _inventory = FindAnyObjectByType<Inventory>();
            }

            bool holding = TryGetHeldPipe(out PipeFamily family);

            // The held item IS the family: a water pipe drives the liquid rule, a gas pipe
            // the gas rule. There is no separate toggle to forget to set.
            if (holding) LiquidPipeSelection.Family = family;

            // Resize only over an unblocked world: a menu, a seat or another dial must not
            // let V + scroll stretch a pipe behind it.
            if (holding && !_wheel.IsOpen && !UIState.IsBlocking) HandleLengthAdjust();

            // Ticked unconditionally. The dial pushes its own UIState block on open, so
            // testing IsBlocking before this call would freeze an open dial forever.
            _wheel.Tick(InputAction.BuildWheel, holding);

            if (holding && !_wheel.IsOpen && !RadialWheelController.AnyOpen && !UIState.IsBlocking)
            {
                string key = GameSettings.GetKey(InputAction.BuildWheel);
                // The prompt state folds the length in as well, so stretching a straight
                // run refreshes the readout without a per-frame string build.
                int state = ((int)LiquidPipeSelection.Variant * 8) + LiquidPipeSelection.StraightLength;
                if (PromptChanged(state, key))
                {
                    string variantName = LiquidPipeSelection.GetVariantDisplayName(LiquidPipeSelection.Variant);
                    string vHint = LiquidPipeSelection.IsStraight
                        ? "  ·  HOLD V + SCROLL TO RESIZE"
                        : string.Empty;
                    CachePrompt("[" + key + "]  " + FamilyLabel() + " PIPE  ·  " + variantName + vHint);
                }
                ShowCachedPrompt();
            }
            else HideCachedPrompt();
        }

        private string FamilyLabel()
            => LiquidPipeSelection.Family == PipeFamily.Gas ? "GAS" : "FLUID";

        /// <summary>V plus scroll resizes the straight run. Ctrl is reserved for rotation.</summary>
        private void HandleLengthAdjust()
        {
            if (LiquidPipeSelection.Variant != LiquidPipeVariant.Straight) return;

            float scroll = GridInput.Scroll;
            if (Mathf.Abs(scroll) <= 0.01f) return;

#if ENABLE_INPUT_SYSTEM || VE_HAS_INPUT_SYSTEM
            bool vHeld = UnityEngine.InputSystem.Keyboard.current != null
                         && UnityEngine.InputSystem.Keyboard.current.vKey.isPressed;
#else
            bool vHeld = Input.GetKey(KeyCode.V);
#endif
            if (!vHeld) return;

            int oldLength = LiquidPipeSelection.StraightLength;
            LiquidPipeSelection.AdjustLength(scroll > 0f ? 1 : -1);
            if (LiquidPipeSelection.StraightLength == oldLength) return;

            BuildFeedbackHud.Show("Pipe Length",
                ((int)LiquidPipeSelection.StraightLengthMetres) + " m  ·  hold V + scroll",
                null, UITheme.AccentCyan);
        }

        /// <summary>
        /// Retried on every call and never caches a null: the UI root can be missing when a
        /// scene loads, and a dial that gave up on the first miss would never appear again.
        /// </summary>
        private VisualElement ResolveHost()
        {
            if (_host != null && _host.panel != null) return _host;
            var controller = GameUIController.Instance;
            var document = controller != null
                ? controller.GetComponentInChildren<UIDocument>(true)
                : null;
            if (document == null) document = FindAnyObjectByType<UIDocument>();
            _host = document != null ? document.rootVisualElement : null;
            return _host;
        }

        private void FillOptions(List<RadialOption> options)
        {
            for (int i = 0; i < Descriptors.Length; i++)
            {
                VariantDescriptor d = Descriptors[i];
                options.Add(new RadialOption
                {
                    Title = d.Title,
                    Description = d.Blurb,
                    Icon = MachineShapeIcons.Pipe(d.Variant.ToString()),
                    Available = true,
                    Affordable = true,
                    Selected = d.Variant == LiquidPipeSelection.Variant
                });
            }
        }

        private bool Confirm(int index)
        {
            if (index < 0 || index >= Descriptors.Length) return true;
            LiquidPipeSelection.Variant = Descriptors[index].Variant;
            BuildFeedbackHud.Show(FamilyLabel() + " Pipe Fitting",
                LiquidPipeSelection.GetVariantDisplayName(LiquidPipeSelection.Variant), null, UITheme.AccentCyan);
            return true;
        }

        /// <summary>
        /// True when the held block carries a liquid or gas pipe, with the family that pipe
        /// belongs to. Every liquid tier is one WaterPipe prefab and every gas tier one
        /// GasPipe prefab, so the prefab is the only thing that has to be asked - and it is
        /// asked once, then cached, because this runs every frame.
        /// </summary>
        private bool TryGetHeldPipe(out PipeFamily family)
        {
            family = PipeFamily.Liquid;
            if (_inventory == null) return false;

            var stack = _inventory.ActiveStack;
            if (stack == null || stack.IsEmpty || !(stack.item is BlockItem block) || block.placedPrefab == null)
                return false;

            return LiquidPipeSelection.TryResolvePipeFamily(block.placedPrefab, out family);
        }
    }
}
