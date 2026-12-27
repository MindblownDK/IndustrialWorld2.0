// Assets/Scripts/UI/LiquidPipeShapeWheel.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║          LIQUID / GAS PIPE SHAPE WHEEL (21.1.0)                   ║
// ║                                                                  ║
// ║  The seven fittings of Fluids/LiquidPipeMeshBuilder on the same   ║
// ║  shared radial dial the energy pipe uses: same open/close key,    ║
// ║  same hover styling, same dirty-checked prompt. The wheel owns    ║
// ║  nothing but the choice - topology still belongs to               ║
// ║  GridLiquidNetwork on a grid and FluidNetworkManager off it.      ║
// ║                                                                  ║
// ║  Still owns V + Scroll length adjustment for the straight pipe,   ║
// ║  exactly as EnergyPipeShapeWheel does.                            ║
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
            new VariantDescriptor { Variant = LiquidPipeVariant.Straight,     Title = "STRAIGHT",   Blurb = "Straight run. Hold V and scroll to set 1-5 m." },
            new VariantDescriptor { Variant = LiquidPipeVariant.ElbowRight,   Title = "90 ELBOW",   Blurb = "Ninety-degree horizontal turn to the right." },
            new VariantDescriptor { Variant = LiquidPipeVariant.ElbowUp,      Title = "90 RISER",   Blurb = "Ninety-degree vertical bend going upward." },
            new VariantDescriptor { Variant = LiquidPipeVariant.Tee,          Title = "T-JUNCTION", Blurb = "Three-way junction: through run plus one side branch." },
            new VariantDescriptor { Variant = LiquidPipeVariant.Cross,        Title = "4-WAY CROSS",Blurb = "Planar four-way cross with a port on every face." },
            new VariantDescriptor { Variant = LiquidPipeVariant.EndCap,       Title = "END-CAP",    Blurb = "Bolted termination: one port, machined closed cap." },
            new VariantDescriptor { Variant = LiquidPipeVariant.ValveCoupler, Title = "VALVE GLASS",Blurb = "Inline valve body with a sight-glass band." }
        };

        private Inventory _inventory;
        private VisualElement _host;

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
            if (_inventory == null) _inventory = FindAnyObjectByType<Inventory>();

            bool holding = TryGetHeldPipe(out _, out PipeFamily family);

            // The held item IS the family: a water pipe drives the liquid rule, a gas pipe
            // the gas rule. There is no separate toggle to forget to set.
            if (holding) LiquidPipeSelection.Family = family;

            // Never fight a panel, a menu or a seat for the scroll wheel.
            if (UIState.IsBlocking)
            {
                HideCachedPrompt();
                return;
            }

            if (holding && !_wheel.IsOpen) HandleLengthAdjust();

            _wheel.Tick(InputAction.BuildWheel, holding);

            if (holding && !_wheel.IsOpen)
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

        private VisualElement ResolveHost()
        {
            if (_host != null && _host.panel != null) return _host;
            var controller = GameUIController.Instance;
            var document = controller != null ? controller.GetComponent<UIDocument>() : FindAnyObjectByType<UIDocument>();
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
        /// True when the held block carries a liquid or gas pipe. Same lookup the builder
        /// uses, so the wheel and the placer always agree on what counts as a pipe - no
        /// placement logic is touched here.
        /// </summary>
        private bool TryGetHeldPipe(out BlockItem block, out PipeFamily family)
        {
            block = null;
            family = PipeFamily.Liquid;
            if (_inventory == null) return false;

            var stack = _inventory.ActiveStack;
            if (stack == null || stack.IsEmpty || !(stack.item is BlockItem b) || b.placedPrefab == null)
                return false;

            if (b.placedPrefab.GetComponentInChildren<WaterPipe>(true) != null)
            {
                block = b;
                family = PipeFamily.Liquid;
                return true;
            }
            if (b.placedPrefab.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null)
            {
                block = b;
                family = PipeFamily.Gas;
                return true;
            }
            return false;
        }
    }
}
