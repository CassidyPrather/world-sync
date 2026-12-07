using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.Constraint.Components;
using VRC.SDK3.Dynamics.Contact.Components;
using VRC.SDKBase;
using Wirenook.WorldSync.Core;

namespace Wirenook.WorldSync.Editor
{
    /// <summary>
    /// Runs an anchor bus in the editor, as far as the editor can: two copies
    /// of the generated animator, one playing the wearer's client and one a
    /// viewer's, with the three things only VRChat provides stood in for.
    ///
    ///   Parameter drivers. The SDK's driver behaviours do nothing outside
    ///   the client, so each animator is watched for the states it enters
    ///   and their drivers' sets and copies are carried out here, on the
    ///   client they would run on.
    ///
    ///   Contacts. The wearer's two readings are worked out from where the
    ///   cursor is said to be, by the same arithmetic the rig's constraints
    ///   are weighted to perform.
    ///
    ///   The network. Every so often the synced parameters are copied from
    ///   wearer to viewer, floats rounded to the eight bits they travel in.
    ///   How often is varied, and so is whether the viewer's floats jump to
    ///   new values or ease towards them.
    ///
    /// What this proves is the generated state machines and their timing:
    /// that placing a slot stores the right numbers, that a viewer who hears
    /// the broadcast ends up with every slot in the right place, and that
    /// clearing reaches them too. It cannot prove that VRChat's contacts,
    /// constraints and drivers behave as stood in for here.
    /// </summary>
    public static class AnchorBusCheck
    {
        /// <summary>Seconds one frame of a <see cref="Client"/> lasts.</summary>
        public const float Step = 0.02f;
        private static readonly string[] Axes = { "X", "Y", "Z" };

        private static readonly Vector3[] Places =
        {
            new Vector3(3.2f, 1.5f, -7.8f),
            new Vector3(-120.4f, 36.7f, 88.9f),
            new Vector3(0.011f, -0.02f, 0.03f),
            new Vector3(400.25f, -80.5f, -333.3f),
            new Vector3(-511f, 250f, 511f),
            new Vector3(12.75f, 0f, 44.1f),
            new Vector3(-0.6f, 2.2f, 0.9f),
        };

        /// <summary>Which way each of those is faced, in degrees about the vertical, on a bus that carries headings.</summary>
        private static readonly float[] Facings = { 0f, 37f, 90f, 135.5f, 179f, -179f, -92f, -45f, -3f, 180f, 163f, -170f };

        /// <summary>How far a slot's heading may be from the one it was placed with, in degrees: the tree that reads it, and eight bits.</summary>
        public const float HeadingAllowed = 2.5f;

        /// <summary>The heading a client has turned a slot to, in degrees.</summary>
        public static float Yaw(Client client, int slot) => client.Pose(slot).localEulerAngles.y;

        /// <param name="wanted">
        /// On a bus whose round reads out only the slots a bool says are
        /// worth it (<see cref="AnchorBus.AddLayers"/>): those bools, in
        /// slot order. They are synced parameters of the feature's. Null
        /// for a bus that reads every slot out.
        /// </param>
        /// <returns>A report ending in "ok" or listing what failed.</returns>
        public static string Run(string prefabPath, string controllerPath, string prefix, int slots,
            string place, string clear, string broadcast, float range = 512f, string[] wanted = null)
        {
            var grid = new WorldGrid(range);
            var problems = new List<string>();
            var text = new StringBuilder();

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (prefab == null || controller == null) return "FAILED\n  missing " + prefabPath + " or " + controllerPath;

            Wiring(prefab, grid, problems);
            if (controller.parameters.Any(parameter => parameter.name == prefix + "/TxTurn")) text.AppendLine(Bands(problems));

            // Three axes each off by up to the resolution, plus single
            // precision at half a kilometre.
            var allowed = grid.Resolution * Mathf.Sqrt(3f) * 1.05f + range * 4e-6f;
            var turn = slots * (AnchorBus.LoadSeconds + AnchorBus.AirSeconds + AnchorBus.GapSeconds);
            text.AppendLine(slots + " slots, range ±" + range + " m, resolution " + (grid.Resolution * 100f).ToString("0.0") +
                            " cm per axis, one turn of the broadcast " + turn.ToString("0.0") + " s");

            // VRChat does not say whether copying a float into an integer
            // parameter rounds or truncates; the scheme has to work for both.
            foreach (var truncate in new[] { false, true })
            {
                using (var wearer = new Client(prefab, controller, prefix, true, truncate))
                {
                    var turned = controller.parameters.Any(parameter => parameter.name == prefix + "/TxTurn");
                    var placed = new Vector3[slots];
                    var faced = new float[slots];
                    var worstPlaced = 0f;
                    var worstFaced = 0f;
                    for (var slot = 1; slot <= slots; slot++)
                    {
                        placed[slot - 1] = Places[(slot - 1) % Places.Length];
                        faced[slot - 1] = Facings[(slot - 1) % Facings.Length];
                        wearer.Cursor = placed[slot - 1];
                        wearer.CursorYaw = faced[slot - 1];
                        // A tap on a menu button.
                        wearer.Animator.SetInteger(place, slot);
                        wearer.Run(0.2f, grid);
                        wearer.Animator.SetInteger(place, 0);
                        wearer.Run(2f * AnchorBus.SettleSeconds + 0.6f, grid);
                        if (!wearer.Animator.GetBool(wearer.Bus + "/" + slot + "/Set"))
                            problems.Add("Slot " + slot + " was not marked as placed on the wearer's client.");
                        worstPlaced = Mathf.Max(worstPlaced, (wearer.Pose(slot).position - placed[slot - 1]).magnitude);
                        if (turned) worstFaced = Mathf.Max(worstFaced, Mathf.Abs(Mathf.DeltaAngle(Yaw(wearer, slot), faced[slot - 1])));
                    }

                    if (turned)
                    {
                        if (worstFaced > HeadingAllowed - 1.5f)
                            problems.Add("The wearer's own copy of a slot faces " + worstFaced.ToString("0.0") + " degrees off the way it was placed.");
                        text.AppendLine((truncate ? "truncating" : "rounding") + ": headings on the wearer's copies within " +
                                        worstFaced.ToString("0.00") + " degrees");
                    }

                    if (worstPlaced > range * 4e-6f + 1e-3f)
                        problems.Add("The wearer's own copy of a slot is off by " + worstPlaced + " m.");
                    text.AppendLine((truncate ? "truncating" : "rounding") + ": placed " + slots + " slots, the wearer's copies within " +
                                    (worstPlaced * 100f).ToString("0.00") + " cm");

                    // A bus that carries values: each slot is given one of its
                    // own, which a viewer has to end up with too. Eight bits
                    // of a synced float is steps of 1/127.
                    var valued = controller.parameters.Any(parameter => parameter.name == prefix + "/TxValue");
                    float Wanted(int slot) => 0.1f + 0.8f * slot / slots;
                    bool Valued(Client client, int slot, float wanted) =>
                        Mathf.Abs(client.Animator.GetFloat(prefix + "/" + slot + "/Value") - wanted) <= 1f / 127f;
                    if (valued)
                        for (var slot = 1; slot <= slots; slot++) wearer.Animator.SetFloat(prefix + "/" + slot + "/Value", Wanted(slot));

                    // Everything is on show: the round is every slot.
                    if (wanted != null)
                        foreach (var name in wanted) wearer.Animator.SetBool(name, true);
                    wearer.Animator.SetBool(broadcast, true);
                    Client last = null;
                    foreach (var (interval, eased, turns, required) in new[]
                             {
                                 (0.1f, false, 2f, true), (0.1f, true, 2f, true), (0.45f, false, 3f, true), (1f, false, 12f, false),
                             })
                    {
                        last?.Dispose();
                        // Someone who arrives after everything was placed.
                        var viewer = new Client(prefab, controller, prefix, false, truncate);
                        if (wanted != null) viewer.AlsoSynced.AddRange(wanted);
                        last = viewer;
                        var complete = -1f;
                        var sinceSync = interval;
                        var elapsed = 0f;
                        while (elapsed < turns * turn + 1f)
                        {
                            wearer.Advance(grid);
                            sinceSync += Step;
                            if (sinceSync >= interval)
                            {
                                sinceSync = 0f;
                                viewer.Receive(wearer);
                            }

                            viewer.Ease(eased);
                            viewer.Advance(grid);
                            elapsed += Step;
                            if (complete < 0f && Enumerable.Range(1, slots).All(slot =>
                                    viewer.Animator.GetBool(viewer.Bus + "/" + slot + "/Set") &&
                                    (viewer.Pose(slot).position - placed[slot - 1]).magnitude <= allowed &&
                                    (!turned || Mathf.Abs(Mathf.DeltaAngle(Yaw(viewer, slot), faced[slot - 1])) <= HeadingAllowed) &&
                                    (!valued || Valued(viewer, slot, Wanted(slot)))))
                                complete = elapsed;
                        }

                        var worst = Enumerable.Range(1, slots).Max(slot => (viewer.Pose(slot).position - placed[slot - 1]).magnitude);
                        var label = "  an update every " + interval + " s" + (eased ? ", floats eased" : "") + ": ";
                        if (complete >= 0f && worst <= allowed)
                        {
                            text.AppendLine(label + "whole layout after " + complete.ToString("0.0") + " s, worst error " +
                                            (worst * 100f).ToString("0.0") + " cm (allowed " + (allowed * 100f).ToString("0.0") + ")");
                        }
                        else
                        {
                            var astray = valued ? Enumerable.Range(1, slots).Count(slot => !Valued(viewer, slot, Wanted(slot))) : 0;
                            text.AppendLine(label + "NOT the whole layout after " + elapsed.ToString("0.0") + " s (worst error " + worst.ToString("0.000") + " m" +
                                            (valued ? ", " + astray + " values astray" : "") + ")");
                            if (required) problems.Add("A viewer updated every " + interval + " s did not get the layout.");
                        }
                    }

                    if (valued)
                    {
                        // The wearer turns a dial: the slot is read out
                        // ahead of its turn, however long the round is, and
                        // only once.
                        var dialled = slots;
                        // Turned while the first slot is being read out, a
                        // round away from its own turn. Turned while its own
                        // slot is on the air, a value is rightly read out
                        // twice: once as it was, and once as it now is.
                        if (slots > 1)
                        {
                            for (var waited = 0f; waited < 2f * turn && Mathf.RoundToInt(wearer.Animator.GetFloat(prefix + "/Slot")) != 1; waited += Step)
                            {
                                wearer.Advance(grid);
                                last.Ease(false);
                                last.Advance(grid);
                            }
                        }

                        wearer.Animator.SetFloat(prefix + "/" + dialled + "/Value", 0.05f);
                        var heard = -1f;
                        var aired = 0;
                        var wasOnAir = false;
                        var sinceUpdate = 0f;
                        for (var elapsed = 0f; elapsed < 6f; elapsed += Step)
                        {
                            wearer.Advance(grid);
                            sinceUpdate += Step;
                            if (sinceUpdate >= 0.1f)
                            {
                                sinceUpdate = 0f;
                                last.Receive(wearer);
                            }

                            last.Ease(false);
                            last.Advance(grid);
                            var onAir = Mathf.RoundToInt(wearer.Animator.GetFloat(prefix + "/Slot")) == dialled;
                            if (onAir && !wasOnAir && elapsed < 3f) aired++;
                            wasOnAir = onAir;
                            if (heard < 0f && Valued(last, dialled, 0.05f)) heard = elapsed;
                        }

                        if (heard < 0f || heard > 3f)
                            problems.Add("A value the wearer changed had not reached a viewer after " + (heard < 0f ? "6" : heard.ToString("0.0")) + " s.");
                        if (slots > 3 && aired > 1)
                            problems.Add("A value changed once was read out " + aired + " times in three seconds: the request was not let go of.");
                        text.AppendLine("  a value changed by the wearer: with the viewer after " + heard.ToString("0.0") + " s");
                    }

                    if (wanted != null && slots > 2)
                    {
                        // Two things on show out of all there could be: someone
                        // who loads the avatar now waits for those two, not for
                        // a round of every slot.
                        var shown = new[] { 2, slots };
                        for (var slot = 1; slot <= slots; slot++) wearer.Animator.SetBool(wanted[slot - 1], shown.Contains(slot));
                        wearer.Run(turn + 1f, grid);
                        using (var late = new Client(prefab, controller, prefix, false, truncate))
                        {
                            late.AlsoSynced.AddRange(wanted);
                            var have = -1f;
                            var sinceUpdate = 0.1f;
                            var each = AnchorBus.LoadSeconds + AnchorBus.AirSeconds + AnchorBus.GapSeconds;
                            var patience = 2f * shown.Length * each + 1f;
                            for (var elapsed = 0f; elapsed < patience && have < 0f; elapsed += Step)
                            {
                                wearer.Advance(grid);
                                sinceUpdate += Step;
                                if (sinceUpdate >= 0.1f)
                                {
                                    sinceUpdate = 0f;
                                    late.Receive(wearer);
                                }

                                late.Ease(false);
                                late.Advance(grid);
                                if (shown.All(slot => late.Animator.GetBool(late.Bus + "/" + slot + "/Set") &&
                                                      (late.Pose(slot).position - placed[slot - 1]).magnitude <= allowed))
                                    have = elapsed;
                            }

                            if (have < 0f)
                                problems.Add("With " + shown.Length + " of " + slots + " slots on show, someone who loaded the avatar late did not have them after " +
                                             patience.ToString("0.0") + " s: the round is not passing over the rest.");
                            text.AppendLine("  " + shown.Length + " of " + slots + " on show, and a late arrival has them after " +
                                            (have < 0f ? "more than " + patience.ToString("0.0") : have.ToString("0.0")) + " s (a round of every slot is " +
                                            turn.ToString("0.0") + " s)");
                        }

                        for (var slot = 1; slot <= slots; slot++) wearer.Animator.SetBool(wanted[slot - 1], true);
                        wearer.Run(0.2f, grid);
                    }

                    // Clearing has to reach a viewer who already has the layout.
                    wearer.Animator.SetBool(clear, true);
                    wearer.Run(0.3f, grid);
                    wearer.Animator.SetBool(clear, false);
                    var since = 0f;
                    for (var elapsed = 0f; elapsed < 1.5f * turn; elapsed += Step)
                    {
                        wearer.Advance(grid);
                        since += Step;
                        if (since >= 0.1f)
                        {
                            since = 0f;
                            last.Receive(wearer);
                        }

                        last.Ease(false);
                        last.Advance(grid);
                    }

                    var left = Enumerable.Range(1, slots).Count(slot => last.Animator.GetBool(last.Bus + "/" + slot + "/Set"));
                    if (wanted == null)
                    {
                        if (left > 0) problems.Add("After a clear, a viewer still has " + left + " slots placed.");
                        text.AppendLine("  cleared: the viewer has " + left + " slots left");
                    }
                    else
                    {
                        // Such a bus reads nothing out once nothing is on show,
                        // so a viewer keeps the places it had. What it must not
                        // keep is anything on show, and the wearer must not be
                        // able to put a thing back on show that has no place.
                        var showing = wanted.Count(name => last.Animator.GetBool(name));
                        if (showing > 0) problems.Add("After a clear, a viewer still has " + showing + " things on show.");
                        wearer.Animator.SetBool(wanted[0], true);
                        wearer.Run(0.3f, grid);
                        var refused = !wearer.Animator.GetBool(wanted[0]);
                        if (!refused) problems.Add("After a clear, a thing with no place could be switched back on show.");
                        text.AppendLine("  cleared: nothing on show for the viewer; a thing with no place " +
                                        (refused ? "cannot" : "CAN") + " be switched on");
                    }

                    last.Dispose();
                }
            }

            return text + (problems.Count == 0 ? "ok" : "FAILED\n  " + string.Join("\n  ", problems.Distinct()));
        }

        /// <summary>
        /// One client's copy of the avatar, with the client's work done for
        /// it. Public so that a feature built on a bus can play its own
        /// layers the same way: a wearer and a viewer, drivers carried out,
        /// the channel copied across.
        /// </summary>
        public sealed class Client : IDisposable
        {
            public readonly Animator Animator;
            public readonly string Bus;

            /// <summary>Where the bus's cursor is said to be: the readings the wearer's contacts would give are worked out from it.</summary>
            public Vector3 Cursor;

            /// <summary>Which way the cursor is said to face, in degrees about the vertical: the reading of a bus that carries headings is worked out from it.</summary>
            public float CursorYaw;

            /// <summary>
            /// Other synced parameters of the feature's, by name: each
            /// arrives whole, with the channel, on every
            /// <see cref="Receive"/>.
            /// </summary>
            public readonly List<string> AlsoSynced = new List<string>();

            /// <summary>What a driver that draws a number at random draws from. Seeded, so a check runs the same way twice.</summary>
            public System.Random Chance = new System.Random(20261126);

            /// <summary>This client's copy of the prefab.</summary>
            public GameObject Instance => _instance;

            private readonly GameObject _instance;
            private readonly bool _local;
            private readonly bool _truncate;
            private readonly Dictionary<string, AnimatorControllerParameterType> _types;
            private readonly List<Dictionary<int, AnimatorState>> _states = new List<Dictionary<int, AnimatorState>>();
            private readonly int[] _current;
            private readonly Dictionary<string, float> _arriving = new Dictionary<string, float>();

            public Client(GameObject prefab, AnimatorController controller, string bus, bool local, bool truncate)
            {
                Bus = bus;
                _local = local;
                _truncate = truncate;
                _instance = UnityEngine.Object.Instantiate(prefab);
                try
                {
                    // A built avatar has an animator already; a feature prefab has none.
                    Animator = _instance.GetComponent<Animator>();
                    if (Animator == null) Animator = _instance.AddComponent<Animator>();
                    // Nothing here is ever on screen; a built avatar's animator would otherwise skip its transforms.
                    Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    Animator.runtimeAnimatorController = controller;
                    Animator.Rebind();
                    _types = controller.parameters.ToDictionary(parameter => parameter.name, parameter => parameter.type);
                    // VRChat sets its own parameters whatever type the controller gives them.
                    if (_types.ContainsKey("IsLocal")) Write("IsLocal", local ? 1f : 0f);
                    // The wearer is in VR unless a check says otherwise; every client is told the wearer's.
                    if (_types.ContainsKey("VRMode")) Write("VRMode", 1f);
                    foreach (var layer in controller.layers)
                    {
                        _states.Add(layer.stateMachine.states.ToDictionary(
                            state => Animator.StringToHash(layer.name + "." + state.state.name), state => state.state));
                    }

                    _current = new int[controller.layers.Length];
                    Animator.Update(0f);
                }
                catch
                {
                    // Nobody will dispose of a client that was never made; its copy would stay in the open scene.
                    UnityEngine.Object.DestroyImmediate(_instance);
                    throw;
                }
            }

            /// <summary>The name of the state a layer is in; null for a layer the controller does not have.</summary>
            public string State(string layer)
            {
                var index = Animator.GetLayerIndex(layer);
                if (index < 0) return null;
                var hash = Animator.GetCurrentAnimatorStateInfo(index).fullPathHash;
                return _states[index].TryGetValue(hash, out var state) ? state.name : null;
            }

            public Transform Pose(int slot)
            {
                return _instance.GetComponentsInChildren<Transform>(true).First(transform => transform.name == "Slot " + slot);
            }

            public void Run(float seconds, WorldGrid grid)
            {
                for (var elapsed = 0f; elapsed < seconds; elapsed += Step) Advance(grid);
            }

            /// <summary>One frame: the contacts' readings, the animator, and the drivers of any state just entered.</summary>
            public void Advance(WorldGrid grid)
            {
                if (_local)
                {
                    for (var axis = 0; axis < 3; axis++)
                    {
                        // The fine reading is taken against the cell the
                        // animator has moved into place, as it is in the rig.
                        var cell = Mathf.RoundToInt(Animator.GetFloat(Bus + "/Cursor" + Axes[axis]));
                        Animator.SetFloat(Bus + "/Coarse_SenderLocalPosition" + Axes[axis], grid.CoarseReading(Cursor[axis]));
                        Animator.SetFloat(Bus + "/Fine_SenderLocalPosition" + Axes[axis], grid.Fine(Cursor[axis], cell));
                    }

                    if (_types.ContainsKey(Bus + "/Yaw_SenderLocalPositionX"))
                    {
                        // The point ahead of the cursor, in the world's axes.
                        var radians = CursorYaw * Mathf.Deg2Rad;
                        Animator.SetFloat(Bus + "/Yaw_SenderLocalPositionX", Mathf.Sin(radians) * AnchorBus.HeadingArm);
                        Animator.SetFloat(Bus + "/Yaw_SenderLocalPositionZ", Mathf.Cos(radians) * AnchorBus.HeadingArm);
                    }
                }

                Animator.Update(Step);
                for (var layer = 0; layer < _current.Length; layer++)
                {
                    var now = Animator.GetCurrentAnimatorStateInfo(layer).fullPathHash;
                    if (now == _current[layer]) continue;
                    _current[layer] = now;
                    if (!_states[layer].TryGetValue(now, out var state)) continue;
                    foreach (var driver in state.behaviours.OfType<VRCAvatarParameterDriver>())
                    {
                        if (driver.localOnly && !_local) continue;
                        foreach (var change in driver.parameters) Apply(change);
                    }
                }
            }

            private void Apply(VRC_AvatarParameterDriver.Parameter change)
            {
                switch (change.type)
                {
                    case VRC_AvatarParameterDriver.ChangeType.Set:
                        Write(change.name, change.value);
                        break;
                    case VRC_AvatarParameterDriver.ChangeType.Copy:
                        var value = Read(change.source);
                        if (change.convertRange)
                        {
                            value = change.destMin + (value - change.sourceMin) / (change.sourceMax - change.sourceMin) *
                                (change.destMax - change.destMin);
                        }

                        Write(change.name, value);
                        break;
                    case VRC_AvatarParameterDriver.ChangeType.Random:
                        // Whole numbers for an integer, both ends included, as VRChat draws them.
                        Write(change.name, _types[change.name] == AnimatorControllerParameterType.Int
                            ? Chance.Next(Mathf.RoundToInt(change.valueMin), Mathf.RoundToInt(change.valueMax) + 1)
                            : change.valueMin + (float)Chance.NextDouble() * (change.valueMax - change.valueMin));
                        break;
                    default:
                        throw new NotSupportedException("The check does not stand in for a driver's " + change.type + ".");
                }
            }

            private float Read(string name)
            {
                switch (_types[name])
                {
                    case AnimatorControllerParameterType.Bool: return Animator.GetBool(name) ? 1f : 0f;
                    case AnimatorControllerParameterType.Int: return Animator.GetInteger(name);
                    default: return Animator.GetFloat(name);
                }
            }

            private void Write(string name, float value)
            {
                switch (_types[name])
                {
                    case AnimatorControllerParameterType.Bool:
                        Animator.SetBool(name, value != 0f);
                        break;
                    case AnimatorControllerParameterType.Int:
                        Animator.SetInteger(name, _truncate ? Mathf.FloorToInt(value) : Mathf.RoundToInt(value));
                        break;
                    default:
                        Animator.SetFloat(name, value);
                        break;
                }
            }

            /// <summary>An update arrives from the wearer: the channel, as it survives the network.</summary>
            public void Receive(Client wearer)
            {
                _arriving[Bus + "/Slot"] = Mathf.Round(wearer.Animator.GetFloat(Bus + "/Slot"));
                Animator.SetBool(Bus + "/TxSet", wearer.Animator.GetBool(Bus + "/TxSet"));
                foreach (var axis in Axes)
                {
                    _arriving[Bus + "/Tx" + axis] = Mathf.Round(wearer.Animator.GetFloat(Bus + "/Tx" + axis));
                    _arriving[Bus + "/TxFine" + axis] = WorldGrid.Synced(wearer.Animator.GetFloat(Bus + "/TxFine" + axis));
                }

                // A bus that carries values has eight more bits on the channel, and one that carries headings eight more.
                if (_types.ContainsKey(Bus + "/TxValue"))
                    _arriving[Bus + "/TxValue"] = WorldGrid.Synced(wearer.Animator.GetFloat(Bus + "/TxValue"));
                if (_types.ContainsKey(Bus + "/TxTurn"))
                    _arriving[Bus + "/TxTurn"] = WorldGrid.Synced(wearer.Animator.GetFloat(Bus + "/TxTurn"));

                foreach (var name in AlsoSynced) Write(name, wearer.Read(name));
            }

            /// <summary>Moves this client's synced parameters to what last arrived: at once, or a tenth of a second behind.</summary>
            public void Ease(bool eased)
            {
                foreach (var arriving in _arriving)
                {
                    // Whole numbers are never eased; only the fine floats may be.
                    var smooth = eased && (arriving.Key.Contains("/TxFine") || arriving.Key.EndsWith("/TxValue", StringComparison.Ordinal) ||
                                           arriving.Key.EndsWith("/TxTurn", StringComparison.Ordinal));
                    var held = Animator.GetFloat(arriving.Key);
                    Animator.SetFloat(arriving.Key, smooth ? held + (arriving.Value - held) * Mathf.Min(1f, Step / 0.1f) : arriving.Value);
                }
            }

            public void Dispose()
            {
                UnityEngine.Object.DestroyImmediate(_instance);
            }
        }

        private static void Wiring(GameObject prefab, WorldGrid grid, List<string> problems)
        {
            var origin = AssetDatabase.LoadAssetAtPath<GameObject>(SyncedAnchor.OriginPrefab);
            var world = Find(prefab, "World");
            var frame = world.GetComponents<VRCConstraintBase>();
            if (frame.Length != 2 || frame.Any(constraint => constraint.Sources.Count != 1 || constraint.Sources[0].SourceTransform != origin.transform))
                problems.Add("World needs a parent constraint and a scale constraint, both on the world-origin prefab.");

            Weight(prefab, "Coarse Proxy", grid.CoarseOriginWeight, problems);
            Weight(prefab, "Fine Proxy", grid.FineOriginWeight, problems);

            // The bus's own: a feature may keep contacts of its own under World too, for the world's axes.
            var busContacts = world.GetComponentsInChildren<ContactBase>(true)
                .Where(contact => contact.collisionTags.Any(tag => tag.StartsWith("Wirenook/Bus/", StringComparison.Ordinal))).ToArray();
            foreach (var contact in busContacts)
            {
                if (!contact.localOnly) problems.Add(contact.name + " is not local-only; it would count for rank and run on every client.");
                if (contact.radius > 3f) problems.Add(contact.name + " is larger than VRChat allows a contact to be.");
            }

            // A bus that carries headings has a third pair there: a receiver
            // at the cursor in the world's axes, and a sender ahead of the
            // cursor on an arm that turns with it about the vertical.
            var heading = world.Find("Heading Frame") != null;
            var pairs = heading ? 3 : 2;
            if (busContacts.OfType<VRCContactReceiver>().Count() != pairs || busContacts.OfType<VRCContactSender>().Count() != pairs)
                problems.Add("The bus needs exactly " + pairs + " receivers and " + pairs + " senders under World.");
            if (heading)
            {
                var cursor = Find(prefab, "Cursor");
                var headingFrame = Find(prefab, "Heading Frame");
                var around = headingFrame.GetComponent<VRCPositionConstraint>();
                if (around == null || around.Sources.Count != 1 || around.Sources[0].SourceTransform != cursor || headingFrame.parent != world)
                    problems.Add("The heading's receiver has to ride the cursor by a position constraint, under World, keeping the world's axes.");
                var feel = headingFrame.Find("Heading Receiver")?.GetComponent<VRCContactReceiver>();
                if (feel == null || !feel.localOnly || feel.radius > 3f || feel.transform.localPosition != Vector3.zero ||
                    feel.transform.localRotation != Quaternion.identity)
                    problems.Add("The heading's receiver has to sit at the heading headingFrame's middle, unturned.");

                var arm = Find(prefab, "Heading Arm");
                var follow = arm.GetComponent<VRCPositionConstraint>();
                var turn = arm.GetComponent<VRCRotationConstraint>();
                if (arm.parent != world || follow == null || follow.Sources.Count != 1 || follow.Sources[0].SourceTransform != cursor ||
                    turn == null || turn.Sources.Count != 1 || turn.Sources[0].SourceTransform != cursor ||
                    turn.AffectsRotationX || !turn.AffectsRotationY || turn.AffectsRotationZ)
                    problems.Add("The heading's arm has to hang from World and follow the cursor, turning with it about the vertical only.");
                var ahead = arm.Find("Ahead");
                var sender = ahead != null ? ahead.GetComponent<VRCContactSender>() : null;
                if (sender == null || !sender.localOnly || (ahead.localPosition - new Vector3(0f, 0f, AnchorBus.HeadingArm)).magnitude > 1e-4f)
                    problems.Add("The point a heading is read from has to be a local sender " + AnchorBus.HeadingArm + " m ahead on the arm.");
                if (cursor.Find("Ahead") != null || cursor.Find("Heading Receiver") != null || headingFrame.Find("North") != null)
                    problems.Add("The rig still carries a contact of an older heading rig.");
            }

            // The farthest a reading can be from its receiver has to be within
            // the two spheres' combined radii, or the contact never fires.
            Reach(prefab, "Coarse Receiver", "Coarse Proxy", WorldGrid.CoarseReach * Mathf.Sqrt(3f), problems);
            Reach(prefab, "Fine Receiver", "Fine Proxy", WorldGrid.FineReach * Mathf.Sqrt(3f), problems);
        }

        /// <summary>
        /// The bands a heading is read in, against every heading a tenth of
        /// a degree apart, at the arm's length and at a reading a twentieth
        /// short of it and past it: each reading is taken by some band, and
        /// the heading copied is close to the one it was read from.
        /// </summary>
        /// <returns>The worst error at each length.</returns>
        public static string Bands(List<string> problems)
        {
            var bands = AnchorBus.HeadingBands();
            var text = new StringBuilder("heading bands:");
            foreach (var length in new[] { 1f, 0.95f, 1.05f })
            {
                var worst = 0f;
                for (var tenth = -1800; tenth < 1800; tenth++)
                {
                    var degrees = tenth / 10f;
                    var radians = degrees * Mathf.Deg2Rad;
                    var x = Mathf.Sin(radians) * AnchorBus.HeadingArm * length;
                    var z = Mathf.Cos(radians) * AnchorBus.HeadingArm * length;
                    var taken = bands.FirstOrDefault(band => band.Takes(x, z));
                    if (taken.Name == null)
                    {
                        problems.Add("No band takes a heading of " + degrees + " degrees at " + length + " of the arm.");
                        continue;
                    }

                    worst = Mathf.Max(worst, Mathf.Abs(Mathf.DeltaAngle(taken.Heading(x, z) * 180f, degrees)));
                }

                text.Append(" " + length.ToString("0.00") + " of the arm, worst " + worst.ToString("0.00") + "°;");
                // A reading of the arm's own length is what the rig gives (a synced heading is in steps of 1.4°); the others are slack.
                var allowed = length == 1f ? 1f : 4f;
                if (worst > allowed) problems.Add("The heading bands are " + worst + " degrees out at " + length + " of the arm.");
            }

            return text.ToString();
        }

        private static void Weight(GameObject prefab, string name, float expected, List<string> problems)
        {
            var constraint = Find(prefab, name).GetComponent<VRCPositionConstraint>();
            if (constraint == null || constraint.Sources.Count != 2)
            {
                problems.Add(name + " needs a position constraint with two sources.");
                return;
            }

            if (Mathf.Abs(constraint.Sources[0].Weight - expected) > 1e-3f || Mathf.Abs(constraint.Sources[1].Weight - 1f) > 1e-6f)
                problems.Add(name + " blends with weights " + constraint.Sources[0].Weight + " and " + constraint.Sources[1].Weight +
                             "; expected " + expected + " and 1.");
        }

        private static void Reach(GameObject prefab, string receiver, string sender, float farthest, List<string> problems)
        {
            var reach = Find(prefab, receiver).GetComponent<VRCContactReceiver>().radius +
                        Find(prefab, sender).GetComponent<VRCContactSender>().radius;
            if (reach <= farthest)
                problems.Add(sender + " can be " + farthest + " m from " + receiver + ", beyond their reach of " + reach + " m.");
        }

        private static Transform Find(GameObject root, string name)
        {
            var found = root.GetComponentsInChildren<Transform>(true).FirstOrDefault(transform => transform.name == name);
            if (found == null) throw new InvalidOperationException("The prefab has no object named \"" + name + "\".");
            return found;
        }
    }
}
