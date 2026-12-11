using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.Constraint.Components;
using VRC.SDK3.Dynamics.Contact.Components;
using VRC.SDKBase;
using Wirenook.Assets;
using Wirenook.Assets.Editor;

namespace Wirenook.WorldSync.Editor
{
    /// <summary>
    /// What a placer aims with: a ray the wearer points, and the hand that
    /// points it. <see cref="PlacerRay"/> is one; a feature with a pointer
    /// of its own (the game master's) gives that instead, so that an avatar
    /// casts one ray and not two.
    /// </summary>
    public interface IPlacerAim
    {
        /// <summary>Where the ray ends: moved there on every client that casts it.</summary>
        Transform Dot { get; }

        /// <summary>Bool parameter: the ray has met something.</summary>
        string Hit { get; }

        /// <summary>Turns with the pointing hand: how far it is turned over is read from it.</summary>
        Transform Roll { get; }

        /// <summary>The pointing hand's wrist: the button floats over it.</summary>
        Transform Wrist { get; }

        HumanBodyBones Hand { get; }
    }

    /// <summary>How a placer is built.</summary>
    public sealed class PlacerOptions
    {
        /// <summary>Prefix for the placer's parameters, unique on an avatar.</summary>
        public string Prefix = "Placer";

        /// <summary>The object under the feature's root that holds the rig.</summary>
        public string Holder = "Placer";

        /// <summary>What the placer's animator layers and clips are named with.</summary>
        public string Layers = "Placer";

        /// <summary>Metres from the world origin a thing can be set down at, on each axis.</summary>
        public float Range = 512f;

        /// <summary>Where a thing goes when the ray meets nothing, from the avatar's feet.</summary>
        public Vector3 InFront = new Vector3(0f, 0f, 1f);

        /// <summary>
        /// Two hands: a button over the wrist of the pointing hand, pushed
        /// with the other, and the thing turned by turning the pointing
        /// hand over. Without, a thing is set down from the menu
        /// (<see cref="MenuSet"/>) and turned by a dial (<see cref="Dial"/>).
        /// </summary>
        public bool Hands = true;

        /// <summary>
        /// A dial in the menu turns the thing. With hands as well, it turns
        /// it on top of the wrist (for a wearer at a desk, whose hand does
        /// not turn); without, it is all there is, and at rest the thing
        /// faces the wearer.
        /// </summary>
        public bool Dial;

        /// <summary>"Set down" in the menu, with hands as well as without: for a wearer at a desk.</summary>
        public bool MenuSet;

        /// <summary>
        /// With hands, a dial and "Set down" together: a wearer at a desk
        /// (VRChat's VRMode is not 1) is not read by the hands at all. The
        /// thing faces them at rest and the dial alone turns it, as on a
        /// placer built without hands, and a hand that an emote brings to
        /// where the button would float presses nothing. In VR nothing is
        /// different. For a feature whose wearers at a desk are to have
        /// exactly what a placer without hands gives them.
        /// </summary>
        public bool DeskByMenu;

        /// <summary>Metres the button floats above the wrist of the pointing hand.</summary>
        public float ButtonAbove = 0.12f;

        /// <summary>
        /// Where the feature's sound source is, from the animator's root
        /// (<see cref="WirenookSounds"/>): the button clicks on it. Null for
        /// a silent button.
        /// </summary>
        public string SoundPath = WirenookSounds.SourceName;

        /// <summary>Each thing carries a value (<see cref="PlacerThing.Value"/>), for eight synced bits in all.</summary>
        public bool Values = true;
    }

    /// <summary>One thing a placer is to set down, before it is built.</summary>
    public sealed class PlacerPlan
    {
        public string Name;

        /// <summary>Set down where the wearer stands, at one press, with no aiming.</summary>
        public bool AtFeet;

        /// <summary>What its value rests at, 0 to 1.</summary>
        public float Value;

        public PlacerPlan(string name, bool atFeet = false, float value = 0f)
        {
            Name = name;
            AtFeet = atFeet;
            Value = value;
        }
    }

    /// <summary>One thing a placer can set down.</summary>
    public sealed class PlacerThing
    {
        public string Name { get; internal set; }

        /// <summary>Its slot on the bus, from 1.</summary>
        public int Slot { get; internal set; }

        /// <summary>Set down at the wearer's feet at one press, with no aiming.</summary>
        public bool AtFeet { get; internal set; }

        /// <summary>An object every client moves to where the thing stands, turned the way it faces.</summary>
        public Transform Pose { get; internal set; }

        /// <summary>Synced bool: the thing is on show.</summary>
        public string On { get; internal set; }

        /// <summary>The thing's value, 0 to 1, on every client (<see cref="AnchorBus.Value"/>). Null without values.</summary>
        public string Value { get; internal set; }

        /// <summary>Which way it faces, -1 to 1 for half a turn either way (<see cref="AnchorBus.Heading"/>).</summary>
        public string Heading { get; internal set; }

        /// <summary>Bool, on each client: it knows where the thing stands.</summary>
        public string Placed { get; internal set; }
    }

    /// <summary>
    /// Setting things down in the world, for everyone, with two hands: the
    /// part every feature that leaves something standing shares. Any number
    /// of things stand on one <see cref="AnchorBus"/>, so all of them
    /// together sync what one position, one heading and one value cost,
    /// and a late arrival has the lot within one round of the bus.
    ///
    /// A thing is put down in four steps, all on the wearer's client:
    ///
    ///   aim      the menu names the thing; the wearer alone sees it, as a
    ///            hologram, riding the spot their ray points at (or a step
    ///            in front, when it points at nothing). Turning the
    ///            pointing hand over turns it: thumb up it faces the
    ///            wearer, and a quarter turn of the wrist either way is
    ///            half a turn of the thing
    ///   press    a red button floats over the wrist of the pointing hand,
    ///            following it about but not turning with it, drawn for the
    ///            wearer alone. Pushing the other hand into it sets the
    ///            thing down (so does "Set down" in the menu, with
    ///            <see cref="PlacerOptions.MenuSet"/>): it goes off show for
    ///            everyone and the bus measures the spot and the heading
    ///   air      the bus reads the new spot out ahead of its round
    ///   show     only then is the thing switched on for everyone
    ///
    /// So nobody is ever shown a thing where it used to stand: about two
    /// seconds pass between the press and everyone seeing it. A thing
    /// marked "at feet" skips the aiming and is set down where the wearer
    /// stands, facing the way they face.
    ///
    /// The button wants a deliberate push: a hand has to have been clear of
    /// it since the aiming began, and then come nearly to its middle. It
    /// clicks, and turns white until the thing is stored.
    ///
    /// Each thing has one synced bit of its own, "on show", which the menu
    /// can also switch: off takes the thing away, and on brings it back
    /// where it last stood. It also has a heading and, with
    /// <see cref="PlacerOptions.Values"/>, a value: floats every client reads
    /// under one name, which ride the bus with its place.
    ///
    /// The placer draws the mark the wearer aims with and the button, into
    /// the feature's mesh (<see cref="AddShapes"/>) or a small one of its
    /// own (<see cref="BuildShapes"/>). A feature holds its own bones on a
    /// thing (<see cref="Hold(string,PlacerThing)"/>) and shows them to whom
    /// it likes; <see cref="Reach"/> gives a renderer bounds that reach
    /// wherever things stand and makes the thing being put down a hologram
    /// on it.
    ///
    /// Everything here is decided by the wearer's client from plain
    /// parameters (<see cref="PlacerThing.On"/>, <see cref="Aim"/>,
    /// <see cref="Arming"/>), so a feature can say who else sees what in
    /// any terms it likes.
    /// </summary>
    public sealed class Placer
    {
        public PlacerOptions Options { get; }
        public IPlacerAim Aimer { get; }
        public AnchorBus Bus { get; private set; }
        public IReadOnlyList<PlacerThing> Things => _things;

        /// <summary>The menu's: the number of the thing being aimed, 0 for none. The wearer's client only.</summary>
        public string Aim => Options.Prefix + "/Aim";

        /// <summary>The menu's: the number of a thing to set down at once. The wearer's client only.</summary>
        public string Now => Options.Prefix + "/Now";

        /// <summary>The menu's: set the thing being aimed down.</summary>
        public string Set => Options.Prefix + "/Set";

        /// <summary>The menu's: which way the thing being aimed faces, as a share of a turn.</summary>
        public string Dial => Options.Prefix + "/Dial";

        /// <summary>The menu's: take everything away.</summary>
        public string Clear => Options.Prefix + "/Clear";

        /// <summary>On the wearer's client: how far a hand is into the button, 0 to 1.</summary>
        public string Push => Options.Prefix + "/Push";

        /// <summary>The receiver's parameter for the turn of the wrist; VRChat appends the axis readings.</summary>
        public string RollReading => Options.Prefix + "/Roll";

        /// <summary>On the wearer's client: straight up, as the pointing hand has it, on one of its own axes.</summary>
        public string RollAxis(string axis) => RollReading + "_SenderLocalPosition" + axis;

        /// <summary>On the wearer's client: the number of a thing that has been set down and is not on show yet, 0 for none.</summary>
        public string Arming => Options.Prefix + "/Arming";

        /// <summary>On the wearer's client: the slot the bus is to measure now (<see cref="AnchorBus.AddLayers"/>). For checks; the placer sets it.</summary>
        public string Place => Options.Prefix + "/Place";

        /// <summary>On the wearer's client: the bus reads the layout out. For checks; the placer sets it.</summary>
        public string Air => Options.Prefix + "/Air";

        private string Stored => Options.Prefix + "/Stored";

        /// <summary>Seconds the slot's number stays up before the wearer's client puts the thing on show.</summary>
        public const float ShowAfterAirSeconds = 0.4f;

        /// <summary>Seconds after the aiming begins before the button can be pressed at all.</summary>
        public const float DwellSeconds = 0.3f;

        /// <summary>How far into the button a hand has to come to press it, and how far out again before it counts as let go.</summary>
        public const float PressedAbove = 0.6f;
        public const float ReleasedBelow = 0.2f;

        /// <summary>Metres across the ball round the button that feels for a hand.</summary>
        public const float ButtonReach = 0.07f;

        /// <summary>Metres above the pointing hand the point is that the turn of the wrist is read from.</summary>
        public const float RollArm = 0.5f;

        /// <summary>How many times the thing turns for one turn of the wrist.</summary>
        public const int RollGain = 2;

        /// <summary>How many directions the turn of the wrist is worked out between.</summary>
        public const int RollSamples = 16;

        /// <summary>
        /// How far from the middle the directions of that tree stand. Well
        /// inside what the hand reads while it points anywhere but straight
        /// up or down, so that only the direction counts; as the hand comes
        /// to the vertical the reading shrinks inside it and the turn eases
        /// to none instead of spinning.
        /// </summary>
        public const float RollRing = 0.1f;

        /// <summary>
        /// The size the bounds are held at until there is something to
        /// show, as a share of their whole. Small enough to be a speck at the world's
        /// origin, and not nought: a mesh is skinned in the space of the
        /// object its bounds are measured from, and nothing can be measured
        /// from an object of no size at all.
        /// </summary>
        public const float AtRest = 0.0001f;

        private readonly GameObject _root;
        private readonly List<PlacerThing> _things = new List<PlacerThing>();
        private readonly List<(Transform bone, PlacerThing thing, bool upright)> _held = new List<(Transform, PlacerThing, bool)>();
        private readonly List<SkinnedMeshRenderer> _shared = new List<SkinnedMeshRenderer>();
        private readonly List<(Renderer renderer, PlacerThing thing)> _whole = new List<(Renderer, PlacerThing)>();
        private GameObject _holder;
        private Transform _carry;
        private Transform _extent;
        private Transform _mark;
        private Transform _turn;
        private Transform _twist;
        private Transform _button;
        private Transform _buttonFace;
        private Transform _cap;
        private Transform _capLit;

        private bool LeftHanded => Aimer.Hand == HumanBodyBones.LeftHand;
        private string Lower => Options.Layers.ToLowerInvariant();

        private Placer(GameObject root, IPlacerAim aimer, PlacerOptions options)
        {
            _root = root;
            Aimer = aimer;
            Options = options;
        }

        /// <summary>Call once before editing a prefab that carries a placer.</summary>
        public static void Prepare() => SyncedAnchor.Prepare();

        /// <param name="things">What can be set down, in the order of their slots.</param>
        public static Placer Configure(GameObject root, IPlacerAim aimer, PlacerOptions options, params PlacerPlan[] things)
        {
            if (things.Length == 0) throw new ArgumentException("A placer with nothing to set down.", nameof(things));
            options = options ?? new PlacerOptions();
            if (!options.Hands && !options.MenuSet) throw new ArgumentException("A placer without hands sets things down from the menu: give it MenuSet.");
            if (options.DeskByMenu && !(options.Hands && options.Dial && options.MenuSet))
                throw new ArgumentException("DeskByMenu is for a placer with Hands, Dial and MenuSet: at a desk the menu and the dial are all there is.");
            var placer = new Placer(root, aimer, options);
            placer.Build(things);
            return placer;
        }

        public PlacerThing this[string name] =>
            _things.FirstOrDefault(thing => thing.Name == name) ?? throw new KeyNotFoundException("The placer has nothing called \"" + name + "\".");

        /// <summary>A bone under the placer's holder, at its middle and unturned.</summary>
        public static Transform Bone(GameObject parent, string name, Vector3 position)
        {
            var bone = FeaturePrefab.Child(parent, name).transform;
            bone.localPosition = position;
            bone.localRotation = Quaternion.identity;
            bone.localScale = Vector3.one;
            return bone;
        }

        private void Build(PlacerPlan[] things)
        {
            _holder = FeaturePrefab.Child(_root, Options.Holder);
            var holder = _holder;
            var inFront = FeaturePrefab.Child(holder, "In Front");
            inFront.transform.localPosition = Options.InFront;
            var feet = FeaturePrefab.Child(holder, "Feet");
            feet.transform.localPosition = Vector3.zero;

            // On the ray's dot while it has met something, a step in front
            // while it has not; and turned the way the thing will face.
            var carry = FeaturePrefab.Child(holder, "Carry");
            _carry = carry.transform;
            // One built before headings followed the spot and the avatar's facing together.
            var whole = carry.GetComponent<VRCParentConstraint>();
            if (whole != null) UnityEngine.Object.DestroyImmediate(whole);
            var follow = Constrain<VRCPositionConstraint>(carry);
            follow.AddSource(new VRCConstraintSource { SourceTransform = Aimer.Dot, Weight = 0f });
            follow.AddSource(new VRCConstraintSource { SourceTransform = inFront.transform, Weight = 1f });

            Bus = AnchorBus.Configure(_root, Options.Prefix + "/Bus", things.Length, new[] { _carry, feet.transform }, Options.Range,
                Options.Values ? things.Select(thing => thing.Value).ToArray() : null, headings: true);
            var world = Bus.Pose(1).parent.parent;

            // What the placer's things are drawn with is drawn wherever its
            // bones are, which can be anywhere in the world, so the bounds of
            // its meshes are the bus's whole range, measured from the world's
            // origin. The object they are measured from rests at next to no
            // size, which makes them a speck until there is something to
            // show (KeepDrawn) and whole from then on (the Extent layer).
            //
            // Only the animator may grow them. VRChat ranks an avatar with
            // its constraints at work, and bounds past five metres by six
            // are Very Poor whatever else the avatar is: for five days a
            // constraint held this object at its whole size from the moment
            // the avatar loaded, the SDK went on measuring the speck it
            // rests as, and every avatar with a mesh drawn through a placer
            // was Very Poor on VRChat while it verified Medium here. Nothing
            // that is in force as the avatar rests may size or move this
            // object, and a build is now measured with its constraints
            // settled wherever it is verified.
            //
            // What the constraint was for is real, and is only partly kept.
            // A client does not let an avatar's animator move anything
            // while none of the avatar's renderers is in its view, and a
            // speck at the world's origin is in nobody's; so a viewer's
            // copy grows the bounds, and moves its slots, the first time
            // the wearer's own figure is in that viewer's view after there
            // is something to show, and not before.
            _extent = FeaturePrefab.Child(world.gameObject, "Extent").transform;
            _extent.localScale = Vector3.one * AtRest;
            // One built while a constraint held it whole.
            var grown = _extent.GetComponent<VRCScaleConstraint>();
            if (grown != null) UnityEngine.Object.DestroyImmediate(grown);

            // Which way a thing being aimed faces: the way the wearer does,
            // and then turned by the wrist (or a dial). Kept in the world's
            // frame, so that it is a turn about the vertical and nothing else.
            var facing = FeaturePrefab.Child(holder, "Facing");
            facing.transform.localPosition = Vector3.zero;
            facing.transform.localRotation = Quaternion.identity;
            var turnBase = FeaturePrefab.Child(world.gameObject, "Turn Base");
            Constrain<VRCRotationConstraint>(turnBase).AddSource(new VRCConstraintSource { SourceTransform = facing.transform, Weight = 1f });

            // With both, the dial turns a twist between the base and the
            // wrist's turn; with one, that one turns the turn itself.
            var stale = turnBase.transform.Find("Twist");
            if (Options.Hands && Options.Dial)
            {
                _twist = Bone(turnBase, "Twist", Vector3.zero);
                var loose = turnBase.transform.Find("Turn");
                if (loose != null) UnityEngine.Object.DestroyImmediate(loose.gameObject);
                _turn = Bone(_twist.gameObject, "Turn", Vector3.zero);
            }
            else
            {
                if (stale != null) UnityEngine.Object.DestroyImmediate(stale.gameObject);
                _turn = Bone(turnBase, "Turn", Vector3.zero);
            }

            Constrain<VRCRotationConstraint>(carry).AddSource(new VRCConstraintSource { SourceTransform = _turn, Weight = 1f });

            _mark = Bone(holder, "Mark", Vector3.zero);
            var ride = Constrain<VRCParentConstraint>(_mark.gameObject);
            ride.AddSource(new VRCConstraintSource { SourceTransform = Bus.Cursor, Weight = 1f });

            Hands(holder, world.gameObject);

            for (var index = 0; index < things.Length; index++)
            {
                var slot = index + 1;
                _things.Add(new PlacerThing
                {
                    Name = things[index].Name,
                    Slot = slot,
                    AtFeet = things[index].AtFeet,
                    Pose = Bus.Pose(slot),
                    On = Options.Prefix + "/" + things[index].Name.Replace(" ", ""),
                    Value = Options.Values ? Bus.Value(slot) : null,
                    Heading = Bus.Heading(slot),
                    Placed = Bus.Placed(slot),
                });
            }

            // A placer built when a fist was the click said so to everyone, and took the hand's pose.
            var claim = holder.GetComponent<WirenookHandClaim>();
            if (claim != null) UnityEngine.Object.DestroyImmediate(claim);
        }

        /// <summary>
        /// What two hands need: a reading of how the pointing hand is
        /// turned over, and the button for the other. A placer built
        /// without hands has neither, and loses them if it had them.
        /// </summary>
        private void Hands(GameObject holder, GameObject world)
        {
            var frame = world.transform.Find("Hand Frame");
            var feel = Aimer.Roll.Find("Roll Receiver");
            var button = holder.transform.Find("Button");
            if (!Options.Hands)
            {
                foreach (var gone in new[] { frame, feel, button })
                    if (gone != null) UnityEngine.Object.DestroyImmediate(gone.gameObject);
                return;
            }

            // The turn of the wrist. A point straight above the hand, in
            // the world, read by a receiver that turns with the hand: what
            // it reads is "up" as the hand has it, and how that lies across
            // the hand is how far the hand is turned over.
            var above = FeaturePrefab.Child(FeaturePrefab.Child(world, "Hand Frame"), "Above");
            Constrain<VRCPositionConstraint>(above.transform.parent.gameObject)
                .AddSource(new VRCConstraintSource { SourceTransform = Aimer.Roll, Weight = 1f });
            above.transform.localPosition = new Vector3(0f, RollArm, 0f);
            var sender = FeaturePrefab.Ensure<VRCContactSender>(above);
            sender.shapeType = ContactBase.ShapeType.Sphere;
            sender.radius = 0.1f;
            sender.localOnly = true;
            sender.collisionTags = new List<string> { Tag("roll") };

            var receiver = FeaturePrefab.Ensure<VRCContactReceiver>(FeaturePrefab.Child(Aimer.Roll.gameObject, "Roll Receiver"));
            receiver.shapeType = ContactBase.ShapeType.Sphere;
            // The hand is scaled with the avatar and the point above it is not.
            receiver.radius = 2.5f;
            receiver.localOnly = true;
            receiver.allowSelf = true;
            receiver.allowOthers = false;
            receiver.collisionTags = new List<string> { Tag("roll") };
            receiver.receiverType = ContactReceiver.ReceiverType.Constant;
            receiver.parameter = RollReading;
            receiver.advancedParameters = ContactReceiver.AdvancedParameter.SenderLocalPosition;

            // The button: over the wrist of the pointing hand, where the
            // other hand finds it without looking away from what is being
            // aimed. It follows the wrist about and keeps the avatar's own
            // upright, so turning the hand over to turn the thing leaves it
            // where it is; it leans back toward the wearer.
            _button = Bone(holder, "Button", Vector3.zero);
            _button.localRotation = Quaternion.identity;
            Constrain<VRCPositionConstraint>(_button.gameObject).AddSource(new VRCConstraintSource { SourceTransform = Aimer.Wrist, Weight = 1f });
            _buttonFace = Bone(_button.gameObject, "Face", new Vector3(0f, Options.ButtonAbove, 0f));
            _buttonFace.localRotation = Quaternion.Euler(-35f, 0f, 0f);
            // Shapes of a build that had the button in front of the chest.
            foreach (var old in new[] { "Cap", "Press" })
            {
                var gone = _button.Find(old);
                if (gone != null) UnityEngine.Object.DestroyImmediate(gone.gameObject);
            }

            _cap = Bone(_buttonFace.gameObject, "Cap", new Vector3(0f, CapRest, 0f));
            _capLit = Bone(_cap.gameObject, "Lit", Vector3.zero);

            var press = FeaturePrefab.Ensure<VRCContactReceiver>(Bone(_buttonFace.gameObject, "Press", new Vector3(0f, 0.05f, 0f)).gameObject);
            press.shapeType = ContactBase.ShapeType.Sphere;
            press.radius = ButtonReach;
            press.localOnly = true;
            press.allowSelf = true;
            press.allowOthers = false;
            // VRChat's own senders on the hand that does not point: it cannot be pressed by the hand that aims.
            press.collisionTags = LeftHanded ? new List<string> { "HandR", "FingerR" } : new List<string> { "HandL", "FingerL" };
            press.receiverType = ContactReceiver.ReceiverType.Proximity;
            press.parameter = Push;
        }

        private const float CapRest = 0.02f;
        private const float CapDown = 0.004f;

        /// <summary>Contacts pair up by tag. They are local-only: only the wearer's client reads the hand.</summary>
        private string Tag(string reading) => "Wirenook/Placer/" + Options.Prefix + "/" + reading;

        private static T Constrain<T>(GameObject target) where T : VRCConstraintBase
        {
            var constraint = FeaturePrefab.Ensure<T>(target);
            constraint.ClearSources();
            constraint.IsActive = true;
            // Unlocked constraints re-measure their offset instead of moving the object.
            constraint.Locked = true;
            constraint.FreezeToWorld = false;
            constraint.RebakeOffsetsWhenUnfrozen = false;
            return constraint;
        }

        /// <summary>
        /// Holds a bone on a thing: where the thing stands, turned the way
        /// it faces, and on the wearer's aim while they are putting it
        /// down. The bone is made under the placer's holder if it is not
        /// there.
        /// </summary>
        public Transform Hold(string boneName, PlacerThing thing)
        {
            var bone = Bone(_holder, boneName, Vector3.zero);
            Hold(bone, thing, Vector3.zero);
            return bone;
        }

        /// <summary>Holds a bone of the feature's own on a thing, <paramref name="offset"/> from where it stands, in its own axes.</summary>
        /// <param name="upright">
        /// The bone goes where the thing goes and does not turn with it: it
        /// keeps the world's axes. For a thing with no front (a post), and
        /// above all for one whose mesh is hung between two things, which
        /// only lies straight between them while both ends are turned
        /// alike. The offset is then in the world's axes too.
        /// </param>
        public void Hold(Transform bone, PlacerThing thing, Vector3 offset, bool upright = false)
        {
            // Whatever is drawn under it is set down in the world with the thing, and no part of the wearer's figure.
            FeaturePrefab.Ensure<WirenookApart>(bone.gameObject).withChildren = true;
            _held.RemoveAll(held => held.bone == bone);
            _held.Add((bone, thing, upright));
            if (!upright)
            {
                foreach (var stale in new VRCConstraintBase[] { bone.GetComponent<VRCPositionConstraint>(), bone.GetComponent<VRCRotationConstraint>() })
                    if (stale != null) UnityEngine.Object.DestroyImmediate(stale);
                var constraint = Constrain<VRCParentConstraint>(bone.gameObject);
                constraint.AddSource(new VRCConstraintSource { SourceTransform = thing.Pose, Weight = 1f, ParentPositionOffset = offset });
                constraint.AddSource(new VRCConstraintSource { SourceTransform = Bus.Cursor, Weight = 0f, ParentPositionOffset = offset });
                return;
            }

            var whole = bone.GetComponent<VRCParentConstraint>();
            if (whole != null) UnityEngine.Object.DestroyImmediate(whole);
            var place = Constrain<VRCPositionConstraint>(bone.gameObject);
            place.AddSource(new VRCConstraintSource { SourceTransform = thing.Pose, Weight = 1f });
            place.AddSource(new VRCConstraintSource { SourceTransform = Bus.Cursor, Weight = 0f });
            place.PositionOffset = offset;
            // The bus's World: at the world's origin, in the world's axes, on every client.
            Constrain<VRCRotationConstraint>(bone.gameObject)
                .AddSource(new VRCConstraintSource { SourceTransform = Bus.Pose(1).parent.parent, Weight = 1f });
        }

        /// <summary>
        /// The bone a mesh that is drawn through the placer gives its
        /// renderer as its root, with <see cref="Bounds"/> as its bounds.
        /// </summary>
        public Transform Extent => _extent;

        /// <summary>Bounds that reach everywhere the placer can set a thing down, about <see cref="Extent"/>.</summary>
        public Bounds Bounds => new Bounds(Vector3.zero, Vector3.one * (2f * Bus.Grid.Range));

        /// <summary>
        /// Gives a renderer the placer's root and bounds, so that it is
        /// drawn wherever its bones have gone; and, if it is drawn with the
        /// avatar's toon shader, makes a thing it holds a hologram while
        /// the wearer is putting it down (<see cref="Hologram"/>). Call it
        /// after every <see cref="Hold(string,PlacerThing)"/>.
        ///
        /// Such a renderer draws things set down in the world, and stands
        /// apart from the wearer's figure (<see cref="WirenookApart"/>):
        /// whatever hides the wearer, or draws them as a spectre, leaves it
        /// as it is, and whether a thing on it is shown is its feature's
        /// to say.
        /// </summary>
        /// <param name="copyPath">Where to keep a tagged copy of a mesh this repository did not write (a model's).</param>
        public void Reach(SkinnedMeshRenderer renderer, string copyPath = null)
        {
            FeaturePrefab.Ensure<WirenookApart>(renderer.gameObject);
            renderer.rootBone = _extent;
            renderer.localBounds = Bounds;
            renderer.updateWhenOffscreen = false;
            if (renderer.sharedMaterials.Any(material => material != null && material.shader != null && material.shader.name == ToonMaterial.ShaderName))
                Hologram(renderer, copyPath);
        }

        /// <summary>
        /// Draws the thing being put down as a hologram on a renderer that
        /// holds several, by tagging each vertex with the thing whose held
        /// bone moves it (<see cref="Wirenook.Assets.Editor.Hologram"/>).
        /// </summary>
        public void Hologram(SkinnedMeshRenderer renderer, string copyPath = null)
        {
            var things = _held.ToDictionary(held => held.bone, held => held.thing.Slot);
            Wirenook.Assets.Editor.Hologram.Tag(renderer, bone => things.TryGetValue(bone, out var slot) ? slot : 0, copyPath);
            if (!_shared.Contains(renderer)) _shared.Add(renderer);
        }

        /// <summary>Draws a renderer that holds one thing alone as a hologram, all of it, while that thing is being put down.</summary>
        public void Hologram(Renderer renderer, PlacerThing thing)
        {
            if (!_whole.Any(entry => entry.renderer == renderer)) _whole.Add((renderer, thing));
        }

        /// <summary>
        /// Every clip that shows something drawn through the placer calls
        /// this: it keeps the bounds whole for as long as the clip plays.
        /// Until such a clip has played, or a thing has been on show, the
        /// bounds are a point and nothing is drawn or skinned. This and the
        /// Extent layer are the only things that may grow them: never a
        /// constraint, which VRChat ranks the avatar with.
        /// </summary>
        public void KeepDrawn(ClipBuilder clip)
        {
            PopToggle.Scale(clip, FeaturePrefab.PathTo(_root, _extent), AnimationCurve.Constant(0f, 1f / 60f, 1f));
        }

        /// <summary>Adds the mark the wearer aims with, and the button, to a mesh.</summary>
        public void AddShapes(ShapeMesh mesh, string swatch = "glow-cyan", string pale = "white")
        {
            mesh.On(_mark).Colour(swatch)
                .Ring(0.16f, 0.2f, segments: 16, y: 0.01f)
                // Which way the thing will face.
                .Box(new Vector3(0f, 0.012f, 0.3f), new Vector3(0.03f, 0.012f, 0.2f))
                .Box(new Vector3(0f, 0.012f, 0.42f), new Vector3(0.09f, 0.012f, 0.04f))
                .Colour(pale)
                .Box(new Vector3(0f, 0.25f, 0f), new Vector3(0.012f, 0.5f, 0.012f))
                .Colour(swatch)
                .Ball(new Vector3(0f, 0.5f, 0f), 0.03f, 3, 6);

            if (_button == null) return;
            mesh.On(_buttonFace).Colour("soot").Bend(0f, 0.062f, 0f, CapRest, 0f, 360f, 16);
            mesh.On(_cap).Colour("glow-red").Bend(0f, 0.05f, 0f, 0.03f, 0f, 360f, 16);
            // The same cap a little larger, white: over the red one for as long as a press is being taken.
            mesh.On(_capLit).Colour(pale).Bend(0f, 0.052f, 0f, 0.032f, 0f, 360f, 16);
        }

        /// <summary>
        /// For a feature with no mesh of its own to draw the mark and the
        /// button into: a small one of the placer's, in the shared palette.
        /// The wearer alone ever sees it, about their own hands and where
        /// they point, so the build joins it to the avatar's mesh
        /// (<see cref="WirenookJoinAvatarMesh"/>), where it costs no material
        /// slot of its own.
        /// </summary>
        public SkinnedMeshRenderer BuildShapes(string meshPath, string swatch = "glow-cyan")
        {
            var mesh = new ShapeMesh(WirenookPalette.Uv);
            AddShapes(mesh, swatch);
            var material = AssetDatabase.LoadAssetAtPath<Material>(WirenookMaterials.PathFor(WirenookMaterials.Solid));
            var renderer = mesh.Build(_holder, "Shapes", meshPath, material);
            renderer.rootBone = _extent;
            renderer.localBounds = Bounds;
            renderer.updateWhenOffscreen = false;
            FeaturePrefab.Ensure<WirenookJoinAvatarMesh>(renderer.gameObject);
            return renderer;
        }

        /// <summary>
        /// Adds a two-state layer: <paramref name="forThem"/> while
        /// <paramref name="when"/>'s conditions hold, <paramref name="rest"/>
        /// while <paramref name="unless"/>'s do.
        /// </summary>
        private static (StateBuilder rest, StateBuilder on) Switch(ControllerBuilder fx, string name, Motion forThem, Motion rest,
            Action<TransitionBuilder> when, Action<TransitionBuilder> unless)
        {
            var layer = fx.Layer(name);
            var resting = layer.State("Rest", rest);
            var on = layer.State("For", forThem);
            when(resting.To(on));
            unless(on.To(resting));
            return (resting, on);
        }

        /// <summary>A pop-in layer of the placer's own: in while the wearer is aiming anything.</summary>
        private void ShowWhileAiming(ControllerBuilder fx, string name, string path, Action<ClipBuilder, string> extras = null)
        {
            PopToggle.Layer(fx, name, path,
                on => on.IfTrue("IsLocal").NotEqual(Aim, 0),
                off => off.IfFalse("IsLocal").Or().Equal(Aim, 0),
                (clip, phase) =>
                {
                    if (phase != "off") KeepDrawn(clip);
                    extras?.Invoke(clip, phase);
                });
        }

        /// <summary>
        /// Adds the bus's layers and the placer's own. Call it after every
        /// <see cref="Hold(string,PlacerThing)"/> and <see cref="Reach"/>, and
        /// before the feature adds its own: the first layer here is the one
        /// that rests the bounds at a point.
        /// </summary>
        /// <param name="clearAlso">Parameters of the feature's to set to 0 when everything is cleared.</param>
        public void AddLayers(ControllerBuilder fx, params string[] clearAlso)
        {
            fx.Int(Aim).Int(Now).Bool(Set).Bool(Clear).Int(Place).Int(Arming).Bool(Stored).Bool(Air)
                .Bool("IsLocal").Int("VRMode").Bool(Aimer.Hit).Float(Bus.OnAir).Int(Bus.Pending).Int(Bus.Fresh);
            if (Options.Dial) fx.Float(Dial);
            if (Options.Hands) fx.Float(Push).Float(RollAxis("X")).Float(RollAxis("Y"));
            foreach (var thing in _things) fx.Bool(thing.On).Bool(thing.Placed);

            // The bounds rest at a point, which is how the avatar loads and
            // how it is ranked. From the first time a thing is on show (or,
            // for the wearer, aimed) they are whole, and stay whole until
            // the avatar is loaded again, things on show or not: a viewer's
            // copy can only grow them while the wearer is in that viewer's
            // view, and with bounds that came and went with what is on show
            // it would need that again for every thing set down after a
            // clear. Whole bounds hold the viewer, so from then on the
            // animator always runs.
            var extentPath = FeaturePrefab.PathTo(_root, _extent);
            AnimationClip Sized(string name, float size) => fx.Clip(Lower + " extent " + name, clip =>
                PopToggle.Scale(clip, extentPath, AnimationCurve.Constant(0f, 1f / 60f, size)));
            var extent = fx.Layer(Options.Layers + " Extent");
            var speck = extent.State("None", Sized("none", AtRest));
            var grown = extent.State("Whole", Sized("whole", 1f));
            speck.To(grown).IfTrue("IsLocal").NotEqual(Aim, 0);
            foreach (var thing in _things) speck.To(grown).IfTrue(thing.On);

            // The round reads out what is on show and passes over the rest, so
            // someone who loads the avatar late waits a second for each thing
            // that is out and not for every thing there could be.
            Bus.AddLayers(fx, Place, Clear, Air, _things.Select(thing => thing.AtFeet ? 1 : 0).ToArray(),
                _things.Select(thing => thing.On).ToArray());

            // Where a thing is carried: on the spot the ray has met, or a step in front.
            var carryPath = FeaturePrefab.PathTo(_root, _carry);
            AnimationClip Carried(bool aimed) => fx.Clip(Lower + (aimed ? " carry aimed" : " carry in front"), clip => clip
                .Constant(carryPath, typeof(VRCPositionConstraint), "Sources.source0.Weight", aimed ? 1f : 0f)
                .Constant(carryPath, typeof(VRCPositionConstraint), "Sources.source1.Weight", aimed ? 0f : 1f));
            Switch(fx, Options.Layers + " Spot", Carried(true), Carried(false),
                on => on.IfTrue("IsLocal").NotEqual(Aim, 0).IfTrue(Aimer.Hit),
                off => off.IfFalse("IsLocal").Or().Equal(Aim, 0).Or().IfFalse(Aimer.Hit));

            TurnLayer(fx);
            if (Options.Dial && Options.Hands) TwistLayer(fx);
            ClickLayer(fx);
            PublishLayer(fx);

            // The bus reads the layout out for as long as anything is on show or on its way there.
            var air = fx.Layer(Options.Layers + " Air");
            var quiet = air.State("Quiet");
            var airing = air.State("Airing");
            quiet.Behaviour<VRCAvatarParameterDriver>(driver => Drive(driver, Change(Air, 0f)));
            airing.Behaviour<VRCAvatarParameterDriver>(driver => Drive(driver, Change(Air, 1f)));
            quiet.To(airing).IfTrue("IsLocal").NotEqual(Arming, 0);
            foreach (var thing in _things) quiet.To(airing).IfTrue("IsLocal").IfTrue(thing.On);
            airing.To(quiet).IfFalse("IsLocal");
            var none = airing.To(quiet).Equal(Arming, 0);
            foreach (var thing in _things) none.IfFalse(thing.On);

            // Clearing takes everything off show at once; the bus forgets where it stood.
            var clear = fx.Layer(Options.Layers + " Clear");
            var keeping = clear.State("Keeping");
            var clearing = clear.State("Clearing");
            clearing.Behaviour<VRCAvatarParameterDriver>(driver => Drive(driver,
                _things.Select(thing => Change(thing.On, 0f))
                    .Concat(new[] { Change(Arming, 0f), Change(Stored, 0f), Change(Aim, 0f) })
                    .Concat(clearAlso.Select(name => Change(name, 0f))).ToArray()));
            keeping.To(clearing).IfTrue("IsLocal").IfTrue(Clear);
            clearing.To(keeping).IfFalse(Clear);

            // Nothing is on show that has no place. The menu can switch a
            // thing on that was cleared away, or never set down; nobody
            // would be shown it, and the round, which goes by what is on
            // show, would read out a slot with nothing in it. Where it
            // matters more: someone else's copy may still hold the place it
            // had before the clear, and would show it there until the slot
            // came round.
            var guard = fx.Layer(Options.Layers + " Guard");
            var guarding = guard.State("Guarding");
            foreach (var thing in _things)
            {
                var refuse = guard.State("Refuse " + thing.Name);
                refuse.Behaviour<VRCAvatarParameterDriver>(driver => Drive(driver, Change(thing.On, 0f)));
                guarding.To(refuse).IfTrue("IsLocal").IfTrue(thing.On).IfFalse(thing.Placed);
                refuse.To(guarding).IfFalse(thing.On);
            }

            // The mark: where the thing will stand and which way it will face, for the wearer alone.
            ShowWhileAiming(fx, Options.Layers + " Mark", FeaturePrefab.PathTo(_root, _mark));

            if (_button != null) ButtonLayers(fx);

            // Each bone the placer holds: on its slot, or on the wearer's aim while they carry it.
            foreach (var (bone, thing, upright) in _held)
            {
                var path = FeaturePrefab.PathTo(_root, bone);
                // A model's bones go by names with dots in, which a layer's may not have.
                var label = bone.name.Replace('.', ' ');
                var held = upright ? typeof(VRCPositionConstraint) : typeof(VRCParentConstraint);
                AnimationClip Where(bool carried) => fx.Clip(Lower + " " + label + (carried ? " carried" : " standing"), clip => clip
                    .Constant(path, held, "Sources.source0.Weight", carried ? 0f : 1f)
                    .Constant(path, held, "Sources.source1.Weight", carried ? 1f : 0f));
                Switch(fx, Options.Layers + " " + label + " Where", Where(true), Where(false),
                    on => on.IfTrue("IsLocal").Equal(Aim, thing.Slot),
                    off => off.IfFalse("IsLocal").Or().NotEqual(Aim, thing.Slot));
            }

            HologramLayer(fx);
        }

        /// <summary>
        /// On the wearer's client, while a thing is theirs alone to see
        /// (aimed, or set down and not on show yet): that thing is drawn as
        /// a hologram, on every renderer it is drawn on.
        /// </summary>
        private void HologramLayer(ControllerBuilder fx)
        {
            if (_shared.Count == 0 && _whole.Count == 0) return;
            var layer = fx.Layer(Options.Layers + " Hologram");

            AnimationClip Showing(int slot) => fx.Clip(Lower + " hologram " + slot, clip =>
            {
                foreach (var renderer in _shared)
                    clip.Material<SkinnedMeshRenderer>(FeaturePrefab.PathTo(_root, renderer.transform), Wirenook.Assets.Editor.Hologram.Property, slot);
                foreach (var (renderer, thing) in _whole)
                {
                    var path = FeaturePrefab.PathTo(_root, renderer.transform);
                    var value = thing.Slot == slot ? 1f : 0f;
                    if (renderer is SkinnedMeshRenderer) clip.Material<SkinnedMeshRenderer>(path, Wirenook.Assets.Editor.Hologram.Spectral, value);
                    else clip.Material<MeshRenderer>(path, Wirenook.Assets.Editor.Hologram.Spectral, value);
                }
            });

            var none = layer.State("None", Showing(0));
            foreach (var thing in _things)
            {
                var slot = thing.Slot;
                var showing = layer.State("Thing " + slot, Showing(slot));
                none.To(showing).IfTrue("IsLocal").Equal(Aim, slot);
                none.To(showing).IfTrue("IsLocal").Equal(Aim, 0).Equal(Arming, slot);
                showing.To(none).IfFalse("IsLocal");
                showing.To(none).NotEqual(Aim, slot).NotEqual(Aim, 0);
                showing.To(none).NotEqual(Aim, slot).NotEqual(Arming, slot);
            }
        }

        private static void Facing(ClipBuilder clip, string path, float degrees)
        {
            // Half the angle, by hand: a quaternion and its negative are the
            // same turn, and this keeps to one sign all the way round.
            var half = degrees * 0.5f * Mathf.Deg2Rad;
            clip.Constant(path, typeof(Transform), "m_LocalRotation.x", 0f)
                .Constant(path, typeof(Transform), "m_LocalRotation.y", Mathf.Sin(half))
                .Constant(path, typeof(Transform), "m_LocalRotation.z", 0f)
                .Constant(path, typeof(Transform), "m_LocalRotation.w", Mathf.Cos(half));
        }

        /// <summary>
        /// The turn a reading of the wrist gives, in degrees clockwise from
        /// above: nought with the back of the hand up, half a turn with
        /// the thumb up (whichever hand), and the thing turning the way the
        /// wrist does.
        /// </summary>
        public static float TurnFor(float x, float y) => -RollGain * Mathf.Atan2(x, y) * Mathf.Rad2Deg;

        /// <summary>A dial's steps: an eighth of a turn apart, counted on and never wrapped, so the tree between them has no seam.</summary>
        private BlendTree DialTree(ControllerBuilder fx, string name, string path, float atRest)
        {
            var steps = new List<(float, Motion)>();
            for (var step = 0; step <= 8; step++)
            {
                var degrees = atRest + 45f * step;
                steps.Add((step / 8f, fx.Clip(name + " " + step, clip => Facing(clip, path, degrees))));
            }

            return fx.Tree(name, Dial, steps.ToArray());
        }

        /// <summary>
        /// Turns the thing being aimed, on the wearer's client. With hands:
        /// from how the pointing hand is turned over, twice over, so that
        /// the wrist's half turn is the thing's whole one. An animator has
        /// no arctangent, but a blend tree laid out by direction has: its
        /// clips stand round a ring, each holding the turn for its
        /// direction, and because the turn is doubled the ring closes on
        /// itself with no seam. Without hands: from a dial, facing the
        /// wearer at rest.
        ///
        /// Everyone else's copy rests unturned. Nothing of theirs rides it.
        /// </summary>
        private void TurnLayer(ControllerBuilder fx)
        {
            var path = FeaturePrefab.PathTo(_root, _turn);
            var layer = fx.Layer(Options.Layers + " Turn");
            var resting = layer.State("Resting", fx.Clip(Lower + " turn rest", clip => Facing(clip, path, 0f)));
            StateBuilder turning;
            if (!Options.Hands)
            {
                turning = layer.State("Turning", DialTree(fx, Lower + " turn dial", path, 180f));
            }
            else
            {
                var tree = new BlendTree
                {
                    name = Lower + " turn", blendType = BlendTreeType.FreeformDirectional2D,
                    blendParameter = RollAxis("X"), blendParameterY = RollAxis("Y"), hideFlags = HideFlags.HideInHierarchy,
                };
                AssetDatabase.AddObjectToAsset(tree, fx.Controller);
                tree.AddChild(fx.Clip(Lower + " turn none", clip => Facing(clip, path, 0f)), Vector2.zero);
                for (var sample = 0; sample < RollSamples; sample++)
                {
                    var radians = 2f * Mathf.PI * sample / RollSamples;
                    var x = Mathf.Sin(radians);
                    var y = Mathf.Cos(radians);
                    // Counted on round the ring and never wrapped: twice round is where the signs meet again.
                    var degrees = -RollGain * 360f * sample / RollSamples;
                    tree.AddChild(fx.Clip(Lower + " turn " + sample, clip => Facing(clip, path, degrees)), new Vector2(x, y) * RollRing);
                }

                turning = layer.State("Turning", tree);
            }

            if (!Options.DeskByMenu)
            {
                resting.To(turning).IfTrue("IsLocal").NotEqual(Aim, 0);
                turning.To(resting).Equal(Aim, 0);
                return;
            }

            // At a desk a hand hangs wherever the idle pose leaves it, and
            // what it reads is nobody's choice: the thing faces the wearer,
            // as it does on a placer without hands, and the dial (the twist
            // above this) turns it from there.
            var facing = layer.State("At A Desk", fx.Clip(Lower + " turn at a desk", clip => Facing(clip, path, 180f)));
            resting.To(turning).IfTrue("IsLocal").NotEqual(Aim, 0).Equal("VRMode", 1);
            resting.To(facing).IfTrue("IsLocal").NotEqual(Aim, 0).NotEqual("VRMode", 1);
            turning.To(resting).Equal(Aim, 0);
            facing.To(resting).Equal(Aim, 0);
            turning.To(facing).NotEqual("VRMode", 1);
            facing.To(turning).Equal("VRMode", 1);
        }

        /// <summary>With hands and a dial: the dial turns the thing on top of the wrist, nought at rest.</summary>
        private void TwistLayer(ControllerBuilder fx)
        {
            var path = FeaturePrefab.PathTo(_root, _twist);
            var layer = fx.Layer(Options.Layers + " Twist");
            var resting = layer.State("Resting", fx.Clip(Lower + " twist rest", clip => Facing(clip, path, 0f)));
            var turning = layer.State("Turning", DialTree(fx, Lower + " twist dial", path, 0f));
            resting.To(turning).IfTrue("IsLocal").NotEqual(Aim, 0);
            turning.To(resting).Equal(Aim, 0);
        }

        /// <summary>The button: shown to the wearer while they aim (in VR, where there are hands to push it), sinking under a hand, and white while a press is being taken.</summary>
        private void ButtonLayers(ControllerBuilder fx)
        {
            var buttonPath = FeaturePrefab.PathTo(_root, _button);
            PopToggle.Layer(fx, Options.Layers + " Button", buttonPath,
                on => on.IfTrue("IsLocal").NotEqual(Aim, 0).Equal("VRMode", 1),
                off => off.IfFalse("IsLocal").Or().Equal(Aim, 0).Or().NotEqual("VRMode", 1),
                (clip, phase) =>
                {
                    if (phase != "off") KeepDrawn(clip);
                });

            var capPath = FeaturePrefab.PathTo(_root, _cap);
            fx.Layer(Options.Layers + " Button Cap").State("Cap", fx.Clip(Lower + " button cap", clip => clip
                .Curve(capPath, typeof(Transform), "m_LocalPosition.x", AnimationCurve.Constant(0f, 1f, 0f))
                .Curve(capPath, typeof(Transform), "m_LocalPosition.y", AnimationCurve.Linear(0f, CapRest, 1f, CapDown))
                .Curve(capPath, typeof(Transform), "m_LocalPosition.z", AnimationCurve.Constant(0f, 1f, 0f)))).MotionTime(Push);

            var litPath = FeaturePrefab.PathTo(_root, _capLit);
            AnimationClip Lit(bool lit) => fx.Clip(Lower + (lit ? " button lit" : " button unlit"), clip =>
            {
                PopToggle.Scale(clip, litPath, AnimationCurve.Constant(0f, 1f / 60f, lit ? 1f : 0f));
                if (lit) KeepDrawn(clip);
            });
            Switch(fx, Options.Layers + " Button Lit", Lit(true), Lit(false),
                on => on.IfTrue("IsLocal").NotEqual(Arming, 0),
                off => off.IfFalse("IsLocal").Or().Equal(Arming, 0));
        }

        /// <summary>
        /// The press, on the wearer's client. With hands: a push into the
        /// button while aiming, after the aiming has lasted a moment with
        /// no hand in it. From the menu, "Set down", with or without hands.
        /// Either way, "at once" from the menu with no aiming at all. One
        /// thing at a time: nothing is taken up while the last one is still
        /// on its way to being shown.
        /// </summary>
        private void ClickLayer(ControllerBuilder fx)
        {
            var layer = fx.Layer(Options.Layers + " Click");
            var idle = layer.State("Idle");
            var wait = layer.State("Wait", fx.Clip(Lower + " click dwell", clip => clip.Hold(DwellSeconds)));
            var ready = layer.State("Ready");
            var stored = layer.State("Stored");
            stored.Behaviour<VRCAvatarParameterDriver>(driver => Drive(driver, Change(Place, 0f), Change(Aim, 0f), Change(Stored, 1f)));

            idle.To(wait).IfTrue("IsLocal").NotEqual(Aim, 0).Equal(Arming, 0);
            var armed = wait.To(ready).AfterTime(1f);
            if (Options.Hands) armed.Less(Push, ReleasedBelow);
            foreach (var state in new[] { wait, ready }) state.To(idle).Equal(Aim, 0);
            // The buttons are let go of before the next thing is taken up.
            var letGo = stored.To(idle).Equal(Now, 0);
            if (Options.MenuSet) letGo.IfFalse(Set);
            if (Options.Hands) letGo.Less(Push, ReleasedBelow);
            // At a desk no hand is waited for: where one happens to hang is not a press held.
            if (Options.DeskByMenu) stored.To(idle).Equal(Now, 0).IfFalse(Set).NotEqual("VRMode", 1);

            // If the bus never takes the number up, let go after a while rather than wait for good.
            var giveUp = fx.Clip(Lower + " click wait", clip => clip.Hold(3f));
            foreach (var thing in _things)
            {
                var slot = thing.Slot;
                var click = layer.State("Click " + thing.Name, giveUp);
                click.Behaviour<VRCAvatarParameterDriver>(driver => Drive(driver,
                    Change(thing.On, 0f), Change(Place, slot), Change(Arming, slot), Change(Stored, 0f)));
                // Heard by the wearer alone: nobody else's copy comes this way.
                if (Options.SoundPath != null && Options.Hands) WirenookSounds.PlayOnEnter(click, Options.SoundPath, "click");
                var measuring = layer.State("Measuring " + thing.Name, giveUp);

                if (Options.MenuSet)
                    foreach (var state in new[] { wait, ready }) state.To(click).IfTrue(Set).Equal(Aim, slot);
                if (Options.Hands)
                {
                    var pushed = ready.To(click).Greater(Push, PressedAbove).Equal(Aim, slot);
                    // The button is not out at a desk, and an emote's hand in its place is no press.
                    if (Options.DeskByMenu) pushed.Equal("VRMode", 1);
                }

                idle.To(click).IfTrue("IsLocal").Equal(Now, slot).Equal(Arming, 0);
                foreach (var state in new[] { wait, ready }) state.To(click).Equal(Now, slot);

                click.To(measuring).Equal(Bus.Pending, slot);
                click.To(stored).AfterTime(1f);
                measuring.To(stored).Equal(Bus.Pending, 0);
                measuring.To(stored).AfterTime(1f);
            }
        }

        /// <summary>
        /// Putting a thing on show once everyone can know where it stands:
        /// the wearer's client waits until the bus has turned to the new
        /// spot (<see cref="AnchorBus.Fresh"/> back at 0) and the slot's
        /// number is up, then a little longer for the others to have copied
        /// it.
        /// </summary>
        private void PublishLayer(ControllerBuilder fx)
        {
            var layer = fx.Layer(Options.Layers + " Publish");
            var idle = layer.State("Idle");
            var hold = fx.Clip(Lower + " publish wait", clip => clip.Hold(ShowAfterAirSeconds));
            foreach (var thing in _things)
            {
                var slot = thing.Slot;
                var aired = layer.State("Aired " + thing.Name, hold);
                var show = layer.State("Show " + thing.Name);
                show.Behaviour<VRCAvatarParameterDriver>(driver => Drive(driver, Change(thing.On, 1f), Change(Arming, 0f), Change(Stored, 0f)));
                idle.To(aired).IfTrue("IsLocal").Equal(Arming, slot).IfTrue(Stored).Equal(Bus.Fresh, 0)
                    .Greater(Bus.OnAir, slot - 0.5f).Less(Bus.OnAir, slot + 0.5f);
                // Cleared, or overtaken, meanwhile.
                aired.To(idle).NotEqual(Arming, slot);
                aired.To(show).AfterTime(1f);
                show.To(idle).Equal(Arming, 0);
            }
        }

        private static VRC_AvatarParameterDriver.Parameter Change(string name, float value) =>
            new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Set, name = name, value = value };

        /// <summary>A driver that runs on the wearer's client only.</summary>
        private static void Drive(VRCAvatarParameterDriver driver, params VRC_AvatarParameterDriver.Parameter[] changes)
        {
            driver.localOnly = true;
            driver.parameters = changes.ToList();
        }

        /// <summary>
        /// The placer's expression parameters, the bus's included: one
        /// synced bit for each thing, on top of what the bus syncs
        /// (<see cref="AnchorBus.Bits"/>). That the wearer is aiming is
        /// nobody else's business and is not synced.
        /// </summary>
        public IEnumerable<ParameterConfig> Parameters()
        {
            foreach (var parameter in Bus.Parameters()) yield return parameter;
            foreach (var thing in _things) yield return FeaturePrefab.SyncedBool(thing.On);
            yield return Mine(Aim, ParameterSyncType.Int);
            yield return Mine(Now, ParameterSyncType.Int);
            yield return Mine(Clear, ParameterSyncType.Bool);
            if (Options.MenuSet) yield return Mine(Set, ParameterSyncType.Bool);
            if (Options.Dial) yield return Mine(Dial, ParameterSyncType.Float);
            foreach (var name in new[] { Place, Arming, Stored, Air }) yield return Own(name);
            if (Options.Hands)
            {
                yield return Own(Push);
                foreach (var axis in new[] { "X", "Y", "Z" }) yield return Own(RollAxis(axis));
            }
        }

        /// <summary>Synced bits the placer costs with this many things on it.</summary>
        public int SyncedBits => Bus.Bits + _things.Count;

        /// <summary>A parameter the menu sets on the wearer's client and nobody else hears of.</summary>
        private static ParameterConfig Mine(string name, ParameterSyncType type)
        {
            return new ParameterConfig
            {
                nameOrPrefix = name, syncType = type, localOnly = true, saved = false,
                defaultValue = 0f, hasExplicitDefaultValue = true,
            };
        }

        /// <summary>A parameter of the animator's alone: never in the menu, never sent.</summary>
        public static ParameterConfig Own(string name, float defaultValue = 0f)
        {
            return new ParameterConfig
            {
                nameOrPrefix = name, syncType = ParameterSyncType.NotSynced, localOnly = true,
                defaultValue = defaultValue, hasExplicitDefaultValue = true,
            };
        }

        /// <summary>A menu switch that starts and stops aiming a thing.</summary>
        public void MenuAim(GameObject holder, PlacerThing thing, string label, string icon = "aim")
        {
            FeaturePrefab.MenuToggle(holder, label, icon, Aim, thing.Slot);
            Local(holder);
        }

        /// <summary>A menu button that sets a thing down at once: at the wearer's feet for one marked so, otherwise wherever the ray's dot is.</summary>
        public void MenuNow(GameObject holder, PlacerThing thing, string label, string icon = "drop")
        {
            FeaturePrefab.MenuButton(holder, label, icon, Now, thing.Slot);
            Local(holder);
        }

        /// <summary>A menu switch for whether a thing is on show: off takes it away, on brings it back where it last stood.</summary>
        public void MenuShown(GameObject holder, PlacerThing thing, string label, string icon = "seen")
        {
            FeaturePrefab.MenuToggle(holder, label, icon, thing.On);
        }

        /// <summary>
        /// The menu button that sets down whatever is being aimed, and, on a
        /// placer with a dial, the dial beside it that turns it. On a placer
        /// with neither, it takes away what an earlier build left.
        /// </summary>
        /// <param name="dial">False for a page whose things have no front (a round one): the button alone.</param>
        public void MenuSet(GameObject holder, string label = "Set down", string icon = "drop", bool dial = true)
        {
            var beside = holder.transform.parent.Find("Menu Facing");
            if (!Options.MenuSet)
            {
                if (beside != null) UnityEngine.Object.DestroyImmediate(beside.gameObject);
                UnityEngine.Object.DestroyImmediate(holder);
                return;
            }

            FeaturePrefab.MenuButton(holder, label, icon, Set);
            Local(holder);
            if (!Options.Dial || !dial)
            {
                if (beside != null) UnityEngine.Object.DestroyImmediate(beside.gameObject);
                return;
            }

            var facing = FeaturePrefab.Child(holder.transform.parent.gameObject, "Menu Facing");
            FeaturePrefab.MenuRadial(facing, "Turn it", "turn", Dial);
            Local(facing);
            // Straight after the button, wherever that is. Taken out of the
            // row first: an index is counted with the object still in it.
            facing.transform.SetAsLastSibling();
            facing.transform.SetSiblingIndex(holder.transform.GetSiblingIndex() + 1);
        }

        /// <summary>A dial in the menu for a thing's value. It is the wearer's own; the bus tells everyone else.</summary>
        public void MenuValue(GameObject holder, PlacerThing thing, string label, string icon)
        {
            if (thing.Value == null) throw new InvalidOperationException("This placer's things carry no value.");
            FeaturePrefab.MenuRadial(holder, label, icon, thing.Value);
            var item = holder.GetComponent<ModularAvatarMenuItem>();
            item.isSynced = false;
        }

        /// <summary>A menu button that takes everything away.</summary>
        public void MenuClear(GameObject holder, string label = "Clear all", string icon = "clear-all")
        {
            FeaturePrefab.MenuButton(holder, label, icon, Clear);
            Local(holder);
        }

        private static void Local(GameObject holder)
        {
            var item = holder.GetComponent<ModularAvatarMenuItem>();
            item.isSynced = false;
            item.isSaved = false;
        }
    }
}
