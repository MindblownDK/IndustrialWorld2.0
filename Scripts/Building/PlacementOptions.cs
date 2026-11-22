// Assets/Scripts/VoxelEngine/Building/PlacementOptions.cs
//
// ╔══════════════════════════════════════════════════════════════════╗
// ║          PLACEMENT OPTIONS — the shared placement contract       ║
// ║                                                                  ║
// ║  One block, many copies. A foundation run is ten cells, not ten    ║
// ║  clicks, and the mode that lays them is a property of the        ║
// ║  PLAYER, not of the item: you pick SPAN once and every block you ║
// ║  hold afterwards runs. That is the whole reason this file is     ║
// ║  static state rather than a component on the player rig.         ║
// ║                                                                  ║
// ║  The three patterns we ship are named for what they build, not   ║
// ║  for a gesture:                                                  ║
// ║    SINGLE  one block per click, exactly as the game always did   ║
// ║    SPAN    drag a straight run across the aimed face             ║
// ║    PILLAR  drag a stack straight up or down that face            ║
// ║    DECK    drag a FLAT rectangle: side + depth                   ║
// ║    WALL    drag a VERTICAL sheet: horizontal run + up            ║
// ║                                                                  ║
// ║  Nothing here touches the world. It is a selection plus the      ║
// ║  eligibility rule that decides which items may use it, so the    ║
// ║  builder, the HUD and the build wheel all read one source.       ║
// ╚══════════════════════════════════════════════════════════════════╝

using UnityEngine;
using VoxelEngine.Items;

namespace VoxelEngine.Building
{
    /// <summary>How a click lays blocks down. Named for the structure, never for a gesture.</summary>
    public enum PlacementPattern
    {
        Single = 0,
        Span = 1,
        Pillar = 2,
        Deck = 3,
        /// <summary>
        /// 17.49.0-dev: a vertical sheet on the face the player is looking at. A DECK that
        /// had to guess whether it was a floor or a wall was a guess the player could lose;
        /// WALL states it, sits beside the other four patterns where a player looks for it,
        /// and never consults the surface under the crosshair at all.
        /// </summary>
        Wall = 4,
    }

    /// <summary>The step the placement lattice quantises to while placing.</summary>
    public enum PlacementStep
    {
        Metre = 0,
        Half = 1,
        Free = 2,
    }

    /// <summary>
    /// How a run sits on the ground it is laid over.
    ///
    /// 17.45.2-dev: LEVEL is the default and is what a machine wants - the whole plan moves
    /// together, so a deck is flat and square however the dune rolls. FOLLOW GROUND drops
    /// every cell onto the surface beneath it, which is what foundations, decks and rail
    /// beds want on a slope. Both were being applied at once at different times, which is
    /// why the same gesture could come out level on one site and scattered on the next.
    /// </summary>
    public enum PlacementSeat
    {
        Level = 0,
        FollowGround = 1,
    }

    /// <summary>
    /// The player's current placement pattern and lattice step, plus the rule that says
    /// which items are allowed to use them. Read-only outside <see cref="CycledPattern"/>
    /// and friends so no builder can drift out of agreement with the HUD.
    /// </summary>
    public static class PlacementOptions
    {
        /// <summary>Hard cap on a SPAN or PILLAR run. Ten cells is one gesture, not a career.</summary>
        public const int MaxRun = 10;

        /// <summary>Hard cap on a DECK edge; a 4 x 4 deck is sixteen cells including the anchor.</summary>
        // 17.48.1-dev: a wall is bigger than a floor. Four per side capped a deck at 4 x 4
        // and a wall at about five wide by two tall, which is a window, not a wall. Eight per
        // side is what a person builds in one gesture.
        public const int MaxDeckSide = 8;

        /// <summary>Hard cap on any single commit, whatever the mode asks for.</summary>
        // 17.49.0-dev: forty-eight, so a full-width wall (eight wide by five tall) fits in one
        // gesture. The preview pool follows this number, so this is also the ceiling on how
        // many holograms a drag can cost.
        public const int MaxCells = 48;

        private const string K_PATTERN = "ve.placePattern";
        private const string K_STEP = "ve.placeStep";
        private const string K_SEAT = "ve.placeSeat";

        /// <summary>Raised whenever the pattern, the step or the eligibility changes.</summary>
        public static event System.Action Changed;

        private static bool _loaded;
        private static PlacementPattern _pattern = PlacementPattern.Single;
        private static PlacementStep _step = PlacementStep.Metre;
        private static PlacementSeat _seat = PlacementSeat.Level;

        public static PlacementPattern Pattern
        {
            get { EnsureLoaded(); return _itemDefaultActive ? (PlacementPattern)_itemDefaultPattern : _pattern; }
        }

        // 18.14.0-dev: the held item's own default pattern (a strip drags a run by
        // itself). Active only until the player touches the wheel in SetPattern.
        private static int _itemDefaultPattern = -1;
        private static bool _itemDefaultActive;

        public static void ApplyItemDefaultPattern(int raw)
        {
            _itemDefaultPattern = raw;
            _itemDefaultActive = raw >= 0 && System.Enum.IsDefined(typeof(PlacementPattern), raw);
        }

        public static PlacementStep Step
        {
            get { EnsureLoaded(); return _step; }
        }

        /// <summary>Level keeps a plan flat; Follow Ground drapes it over the surface.</summary>
        public static PlacementSeat Seat
        {
            get { EnsureLoaded(); return _seat; }
        }

        /// <summary>Quarter-turn state shared by every placement ghost.</summary>
        public static Vector3Int RotationSteps { get; private set; }

        public static void SetRotationSteps(Vector3Int steps)
        {
            RotationSteps = new Vector3Int((steps.x % 4 + 4) % 4,
                (steps.y % 4 + 4) % 4, (steps.z % 4 + 4) % 4);
        }

        public static void Rotate(int axis, int direction)
        {
            Vector3Int steps = RotationSteps;
            int value = ((axis == 0 ? steps.x : axis == 1 ? steps.y : steps.z)
                + (direction >= 0 ? 1 : -1) + 4) % 4;
            if (axis == 0) steps.x = value;
            else if (axis == 1) steps.y = value;
            else steps.z = value;
            SetRotationSteps(steps);
        }

        public static void ResetRotation() => SetRotationSteps(Vector3Int.zero);

        /// <summary>True when a click should lay a run instead of a single block.</summary>
        public static bool IsMultiPlace => Pattern != PlacementPattern.Single;

        /// <summary>The lattice step in metres, or 0 when the player wants free placement.</summary>
        public static float StepMetres => Step switch
        {
            PlacementStep.Half => 0.5f,
            PlacementStep.Free => 0f,
            _ => 1f,
        };

        public static string PatternName(PlacementPattern pattern) => pattern switch
        {
            PlacementPattern.Span => "SPAN",
            PlacementPattern.Pillar => "PILLAR",
            PlacementPattern.Deck => "DECK",
            PlacementPattern.Wall => "WALL",
            _ => "SINGLE",
        };

        public static string PatternBlurb(PlacementPattern pattern) => pattern switch
        {
            PlacementPattern.Span => "Drag a straight run across the face. Up to ten cells.",
            PlacementPattern.Pillar => "Drag a stack up or down the face. Up to ten cells.",
            PlacementPattern.Deck => "Drag a flat rectangle: side + depth, never up a wall. Up to eight by eight.",
            PlacementPattern.Wall => "Drag a vertical sheet: run + up. Move around the anchor to turn the run from side to depth. Up to eight by eight.",
            _ => "One block per click. The classic.",
        };

        public static string StepName(PlacementStep step) => step switch
        {
            PlacementStep.Half => "0.5 m",
            PlacementStep.Free => "FREE",
            _ => "1 m",
        };

        public static string StepBlurb(PlacementStep step) => step switch
        {
            PlacementStep.Half => "Half-metre lattice: finer detail on decks and interiors.",
            PlacementStep.Free => "No lattice. The block sits exactly where you aim.",
            _ => "The structural metre every foundation and machines share.",
        };

        public static string SeatName(PlacementSeat seat) => seat switch
        {
            PlacementSeat.FollowGround => "FOLLOW GROUND",
            _ => "LEVEL",
        };

        public static string SeatBlurb(PlacementSeat seat) => seat switch
        {
            PlacementSeat.FollowGround => "Every cell drops onto the surface under it - decks and foundations on a slope",
            _ => "The whole plan stays flat and level, however the ground rolls",
        };

        /// <summary>Short caption for a wedge badge.</summary>
        public static string SeatBadge(PlacementSeat seat)
            => seat == PlacementSeat.FollowGround ? "GROUND" : "LEVEL";

        public static PlacementSeat SeatAt(int index)
            => index == 1 ? PlacementSeat.FollowGround : PlacementSeat.Level;

        public static PlacementPattern PatternAt(int index)
            => index switch
            {
                1 => PlacementPattern.Span,
                2 => PlacementPattern.Pillar,
                3 => PlacementPattern.Deck,
                4 => PlacementPattern.Wall,
                _ => PlacementPattern.Single,
            };

        public static PlacementStep StepAt(int index)
            => index switch
            {
                1 => PlacementStep.Half,
                2 => PlacementStep.Free,
                _ => PlacementStep.Metre,
            };

        public static void SetPattern(PlacementPattern pattern)
        {
            EnsureLoaded();
            _itemDefaultActive = false;   // 18.14.0-dev: an explicit wheel pick beats any item default for the session
            if (_pattern == pattern) return;
            _pattern = pattern;
            PlayerPrefs.SetInt(K_PATTERN, (int)_pattern);
            PlayerPrefs.Save();
            Changed?.Invoke();
        }

        public static void SetSeat(PlacementSeat seat)
        {
            EnsureLoaded();
            if (_seat == seat) return;
            _seat = seat;
            PlayerPrefs.SetInt(K_SEAT, (int)_seat);
            PlayerPrefs.Save();
            Changed?.Invoke();
        }

        public static void SetStep(PlacementStep step)
        {
            EnsureLoaded();
            if (_step == step) return;
            _step = step;
            PlayerPrefs.SetInt(K_STEP, (int)_step);
            PlayerPrefs.Save();
            Changed?.Invoke();
        }

        /// <summary>Steps the pattern forward through the ring, wrapping to SINGLE.</summary>
        public static PlacementPattern CycledPattern() => PatternAt(((int)Pattern + 1) % 5);

        public static PlacementStep CycledStep() => StepAt(((int)Step + 1) % 3);

        /// <summary>
        /// Can this item lay runs? Deliberately conservative: anything with a dedicated
        /// snap of its own (conduits, cabled pipes, rails, road cells) keeps its own
        /// placement contract, because a second copy of a pipe is not a copy - it is a
        /// connection, and the connection solver has to see each one individually.
        /// </summary>
        public static bool IsPatternEligible(BlockItem block)
        {
            if (block == null) return false;
            var prefab = block.placedPrefab;
            if (prefab == null) return false;

            // 17.45.0-dev: an explosive owns the build key's wheel. It arms on placement
            // and counts down, so a run of ten of them is not a structure - it is one
            // click away from deleting the base. The bomb claims the dial for its FUSE
            // list instead (see BombHud), and never lays a run.
            if (prefab.GetComponentInChildren<VoxelEngine.Combat.ExplosiveBlock>(true) != null) return false;
            if (prefab.GetComponentInChildren<VoxelEngine.Combat.AntimatterBomb>(true) != null) return false;

            // Rails are laid by the rail tool, never by hand (12.2.0).
            if (prefab.GetComponentInChildren<VoxelEngine.Building.RailTrack>(true) != null) return false;
            if (VoxelEngine.Building.RoadPaver.IsRoadBlock(block)) return false;

            // Conduits and cables: each copy is a graph edge, not a decoration.
            if (prefab.GetComponentInChildren<VoxelEngine.Transport.ItemPipe>(true) != null) return false;
            if (prefab.GetComponentInChildren<VoxelEngine.Gas.GasPipe>(true) != null) return false;
            if (prefab.GetComponentInChildren<VoxelEngine.Fluids.WaterPipe>(true) != null) return false;
            if (prefab.GetComponentInChildren<VoxelEngine.Power.PowerCable>(true) != null) return false;
            if (prefab.GetComponentInChildren<VoxelEngine.Networks.DataCable>(true) != null) return false;

            return true;
        }

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            int pattern = PlayerPrefs.GetInt(K_PATTERN, 0);
            int step = PlayerPrefs.GetInt(K_STEP, 0);
            int seat = PlayerPrefs.GetInt(K_SEAT, 0);
            _pattern = (PlacementPattern)Mathf.Clamp(pattern, 0, 4);
            _step = (PlacementStep)Mathf.Clamp(step, 0, 2);
            _seat = (PlacementSeat)Mathf.Clamp(seat, 0, 1);
        }
    }
}
