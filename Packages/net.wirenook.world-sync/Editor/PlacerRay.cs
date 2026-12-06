using System.Collections.Generic;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.Constraint.Components;
using VRC.Dynamics;
using Wirenook.Assets;
using Wirenook.Assets.Editor;

namespace Wirenook.WorldSync.Editor
{
    /// <summary>
    /// The ray a <see cref="Placer"/> aims with, for a feature that has no
    /// pointer of its own: a VRCRaycast against the world only, cast by the
    /// wearer's client alone and only while they are aiming something.
    ///
    /// In VR it leaves the pointing hand's fingers and runs the way they
    /// point; at a desk, where a hand points nowhere in particular, it
    /// leaves from between the eyes and runs the way the head faces. Which
    /// is VRChat's own VRMode, so one avatar serves both.
    ///
    ///   Aim/Hand/Grip/Fingers  on the hand, fitted to the avatar's fingers
    ///   Aim/Head/Eyes          on the head, at eye height
    ///   Aim/Ray                on one or the other; the raycast
    ///   Dot                    where the ray ends
    ///
    /// It costs one raycast (PC: 1 is Excellent; Android and iOS: 1 and 2
    /// are) and two constraints.
    /// </summary>
    public sealed class PlacerRay : IPlacerAim
    {
        private readonly GameObject _root;
        private readonly string _prefix;
        private Transform _ray;
        private Transform _fingers;
        private Transform _eyes;

        public Transform Dot { get; private set; }
        public string Hit => RayParameter + VRCRaycast.PARAM_HIT;
        public Transform Roll { get; private set; }
        public Transform Wrist { get; private set; }
        public HumanBodyBones Hand { get; }

        private string RayParameter => _prefix + "/Ray";

        private PlacerRay(GameObject root, string prefix, HumanBodyBones hand)
        {
            _root = root;
            _prefix = prefix;
            Hand = hand;
        }

        /// <param name="prefix">Prefix for the ray's parameters, unique on an avatar.</param>
        /// <param name="reach">How far the ray reaches, in metres.</param>
        /// <param name="eyeHeight">Metres above the avatar's feet its eyes are, for a wearer at a desk.</param>
        public static PlacerRay Configure(GameObject root, string prefix, HumanBodyBones hand = HumanBodyBones.RightHand,
            float reach = 20f, float eyeHeight = 1.5f)
        {
            var ray = new PlacerRay(root, prefix, hand);
            ray.Build(reach, eyeHeight);
            return ray;
        }

        private void Build(float reach, float eyeHeight)
        {
            var holder = FeaturePrefab.Child(_root, "Aim");

            var hand = FeaturePrefab.Child(holder, "Hand");
            hand.transform.localPosition = Vector3.zero;
            hand.transform.localRotation = Quaternion.identity;
            FeaturePrefab.AttachToBone(hand, Hand);
            Wrist = hand.transform;
            var grip = FeaturePrefab.Child(hand, "Grip");
            var fit = FeaturePrefab.Ensure<WirenookHandGrip>(grip);
            fit.hand = Hand;
            fit.alongFingers = 0.07f;
            fit.intoPalm = 0f;
            // Nothing is held: the hand keeps its own pose.
            fit.held = new List<WirenookHeldWhen>();
            Roll = grip.transform;
            _fingers = Placer.Bone(grip, "Fingers", Vector3.zero);

            // Between the eyes, facing the way the avatar does, whatever the head bone's own axes are.
            var head = FeaturePrefab.Child(holder, "Head");
            var proxy = FeaturePrefab.Ensure<ModularAvatarBoneProxy>(head);
            proxy.boneReference = HumanBodyBones.Head;
            proxy.subPath = "";
            proxy.attachmentMode = BoneProxyAttachmentMode.AsChildKeepWorldPose;
            head.transform.localPosition = new Vector3(0f, eyeHeight, 0.08f);
            head.transform.localRotation = Quaternion.identity;
            _eyes = Placer.Bone(head, "Eyes", Vector3.zero);

            var ray = FeaturePrefab.Child(holder, "Ray");
            _ray = ray.transform;
            var ride = FeaturePrefab.Ensure<VRCParentConstraint>(ray);
            ride.ClearSources();
            ride.AddSource(new VRCConstraintSource { SourceTransform = _fingers, Weight = 1f });
            ride.AddSource(new VRCConstraintSource { SourceTransform = _eyes, Weight = 0f });
            ride.IsActive = true;
            // Unlocked constraints re-measure their offset instead of moving the object.
            ride.Locked = true;
            ride.FreezeToWorld = false;
            ride.RebakeOffsetsWhenUnfrozen = false;

            var dot = FeaturePrefab.Child(_root, "Dot");
            Dot = dot.transform;

            var raycast = FeaturePrefab.Ensure<VRCRaycast>(ray);
            var serialized = new SerializedObject(raycast);
            serialized.FindProperty("version").enumValueIndex = 1;
            serialized.FindProperty("raycastDirection").vector3Value = Vector3.forward;
            serialized.FindProperty("distance").floatValue = reach;
            serialized.FindProperty("collisionMode").enumValueIndex = 0; // the world only: nothing is set down on a person
            serialized.FindProperty("resultTransform").objectReferenceValue = Dot;
            serialized.FindProperty("applyRotation").boolValue = false;
            serialized.FindProperty("behaviorOnMiss").enumValueIndex = 2; // out at the ray's end
            serialized.FindProperty("parameter").stringValue = RayParameter;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            // Cast only while aiming (AddLayers).
            raycast.enabled = false;
        }

        /// <summary>Casts the ray on the wearer's client while they aim something with <paramref name="placer"/>, from the hand in VR and the head at a desk.</summary>
        public void AddLayers(ControllerBuilder fx, Placer placer)
        {
            fx.Bool("IsLocal").Int("VRMode").Int(placer.Aim).Bool(Hit).Float(RayParameter + VRCRaycast.PARAM_RATIO);
            var lower = placer.Options.Layers.ToLowerInvariant();

            var rayPath = FeaturePrefab.PathTo(_root, _ray);
            AnimationClip Cast(bool casting) => fx.Clip(lower + (casting ? " ray cast" : " ray rest"), clip =>
                clip.Constant(rayPath, typeof(VRCRaycast), "m_Enabled", casting ? 1f : 0f));
            var cast = fx.Layer(placer.Options.Layers + " Ray");
            var rest = cast.State("Rest", Cast(false));
            var casting = cast.State("For", Cast(true));
            rest.To(casting).IfTrue("IsLocal").NotEqual(placer.Aim, 0);
            casting.To(rest).IfFalse("IsLocal").Or().Equal(placer.Aim, 0);

            AnimationClip From(bool hand) => fx.Clip(lower + (hand ? " ray from the hand" : " ray from the head"), clip => clip
                .Constant(rayPath, typeof(VRCParentConstraint), "Sources.source0.Weight", hand ? 1f : 0f)
                .Constant(rayPath, typeof(VRCParentConstraint), "Sources.source1.Weight", hand ? 0f : 1f));
            var from = fx.Layer(placer.Options.Layers + " Ray From");
            var handed = from.State("Hand", From(true));
            var headed = from.State("Head", From(false));
            handed.To(headed).NotEqual("VRMode", 1);
            headed.To(handed).Equal("VRMode", 1);
        }

        /// <summary>The ray's readings, which each client keeps for itself.</summary>
        public IEnumerable<ParameterConfig> Parameters()
        {
            foreach (var name in new[] { Hit, RayParameter + VRCRaycast.PARAM_RATIO, RayParameter + VRCRaycast.PARAM_DISTANCE })
                yield return Placer.Own(name);
        }
    }
}
