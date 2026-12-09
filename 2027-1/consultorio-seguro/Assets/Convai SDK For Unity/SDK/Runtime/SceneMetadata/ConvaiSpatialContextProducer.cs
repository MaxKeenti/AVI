using Convai.Runtime.Core.Registry;
using Convai.Shared.Compatibility;
using System;
using System.Collections.Generic;
using System.Globalization;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.DynamicContext;
using UnityEngine;

namespace Convai.Runtime.SceneMetadata
{
    /// <summary>
    ///     Owned spatial facts driven by the existing world-object polling clock. Values are banded with
    ///     hysteresis so walking or turning rewrites a fact only when it changes meaningfully.
    /// </summary>
    /// <remarks>
    ///     A fact names the character it is measured from, as in <c>Chair: 3 m to Ava's left</c>. A bare
    ///     "left" was repeated to the user as "your left".
    /// </remarks>
    internal sealed class ConvaiSpatialContextProducer
    {
        /// <summary>
        ///     Facts per character: the nearest objects, visible ones first, so spatial facts can never
        ///     crowd the rest of the Dynamic Context past the data message size limit.
        /// </summary>
        internal const int MaxFactsPerCharacter = 24;

        private const float ContextRadiusMetres = 30f;
        private const float EyeHeightMetres = 1.6f;
        private const float MotionThresholdMetres = .02f;
        // An object stays "moving" for this many polls (1 s), so stop-start motion does not flap.
        private const int MotionHoldPolls = 4;
        // A reported band holds until the distance is this many band steps away from it.
        private const float DistanceHysteresisSteps = .75f;
        // A reported direction holds until the bearing is 15° past its 90° sector.
        private const float DirectionHoldDegrees = 60f;

        private static readonly Predicate<ConvaiWorldObject> LacksSpatialContext = item =>
            !item || !item.isActiveAndEnabled || !item.IncludeSpatialContext || !item.IncludeInMetadata || !item.IsValid ||
            !ConvaiSceneObjectProjection.Include(item);

        private readonly Dictionary<ConvaiCharacter, Owned> _owned = new();
        private readonly Dictionary<GameObject, Motion> _motion = new();
        private readonly List<ConvaiWorldObject> _objects = new();
        private readonly List<Candidate> _candidates = new();
        private readonly List<ConvaiWorldObject> _staleFacts = new();
        private readonly List<ConvaiCharacter> _departed = new();
        private readonly List<GameObject> _staleMotion = new();
        private int _poll;

        internal void Poll(IAgentRegistry registry)
        {
            ConvaiLogicalObjectGroup.PollMembership();
            ConvaiWorldObjectRegistry.CopyAllMetadata(_objects);
            _objects.RemoveAll(LacksSpatialContext);
            if (_objects.Count == 0)
            {
                Clear();
                return;
            }

            _poll++;
            IReadOnlyList<IConvaiCharacterAgent> agents = registry?.Characters;
            for (int i = 0; agents != null && i < agents.Count; i++)
            {
                // Facts only matter in a live conversation; a character outside one keeps none.
                if (agents[i] is not ConvaiCharacter character || !character.isActiveAndEnabled || !character.IsInConversation) continue;
                if (!_owned.TryGetValue(character, out Owned owned)) _owned[character] = owned = new Owned();
                owned.Poll = _poll;
                Publish(character, owned.Facts);
            }

            _departed.Clear();
            foreach (KeyValuePair<ConvaiCharacter, Owned> pair in _owned)
                if (pair.Value.Poll != _poll) _departed.Add(pair.Key);
            foreach (ConvaiCharacter character in _departed)
            {
                Retire(character, _owned[character].Facts, true);
                _owned.Remove(character);
            }

            _staleMotion.Clear();
            foreach (KeyValuePair<GameObject, Motion> pair in _motion)
                if (pair.Value.Poll != _poll) _staleMotion.Add(pair.Key);
            foreach (GameObject physical in _staleMotion) _motion.Remove(physical);
        }

        internal void Clear()
        {
            foreach (KeyValuePair<ConvaiCharacter, Owned> pair in _owned) Retire(pair.Key, pair.Value.Facts, true);
            _owned.Clear();
            _motion.Clear();
        }

        private void Publish(ConvaiCharacter character, Dictionary<ConvaiWorldObject, Fact> facts)
        {
            Transform root = character.transform;
            Vector3 position = root.position;
            string observer = string.IsNullOrWhiteSpace(character.CharacterName) ? "the character" : character.CharacterName.Trim();
            Vector3 eye = position + Vector3.up * EyeHeightMetres;
            _candidates.Clear();
            foreach (ConvaiWorldObject item in _objects)
            {
                GameObject physical = ConvaiSceneObjectProjection.Physical(item.gameObject, position);
                if (!physical) continue;
                Motion motion = Sample(physical);
                float distance = Vector3.Distance(position, motion.Point);
                if (distance > ContextRadiusMetres) continue;
                bool visible = !Physics.Linecast(eye, motion.Point, out RaycastHit hit, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
                               hit.transform.IsChildOf(physical.transform);
                int instances = item.TryGetComponent(out ConvaiLogicalObjectGroup group) && group.isActiveAndEnabled ? group.ActiveMemberCount : 1;
                _candidates.Add(new Candidate { Item = item, Point = motion.Point, Distance = distance, Visible = visible, Moving = motion.MovingUntil > _poll, Instances = instances });
            }

            _candidates.Sort();
            for (int i = 0; i < _candidates.Count && i < MaxFactsPerCharacter; i++)
            {
                Candidate candidate = _candidates[i];
                bool known = facts.TryGetValue(candidate.Item, out Fact fact);
                Vector3 local = root.InverseTransformPoint(candidate.Point);
                float bearing = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
                float distance = known && Mathf.Abs(candidate.Distance - fact.Distance) < BandStep(fact.Distance) * DistanceHysteresisSteps
                    ? fact.Distance
                    : Band(candidate.Distance);
                int direction = known && Mathf.Abs(Mathf.DeltaAngle(bearing, fact.Direction * 90f)) <= DirectionHoldDegrees
                    ? fact.Direction
                    : Mathf.RoundToInt(bearing / 90f) & 3;
                string name = candidate.Item.ObjectName;
                bool changed = !known || fact.Name != name || fact.Distance != distance || fact.Direction != direction ||
                               fact.Visible != candidate.Visible || fact.Moving != candidate.Moving || fact.Instances != candidate.Instances;
                fact.Poll = _poll;
                if (changed)
                {
                    fact.Key ??= "scene-object." + ConvaiObjectId.Of(candidate.Item) + ".spatial";
                    fact.Name = name;
                    fact.Distance = distance;
                    fact.Direction = direction;
                    fact.Visible = candidate.Visible;
                    fact.Moving = candidate.Moving;
                    fact.Instances = candidate.Instances;
                    character.DynamicContext.SetState(fact.Key, Describe(fact, observer), ConvaiRespondMode.Silent);
                }
                facts[candidate.Item] = fact;
            }

            Retire(character, facts, false);
        }

        // Aim points are measured once per object per poll, however many characters observe it.
        private Motion Sample(GameObject physical)
        {
            bool found = _motion.TryGetValue(physical, out Motion motion);
            if (found && motion.Poll == _poll) return motion;
            Vector3 point = ConvaiSceneObjectProjection.AimPoint(physical);
            if (found && (point - motion.Point).sqrMagnitude > MotionThresholdMetres * MotionThresholdMetres)
                motion.MovingUntil = _poll + MotionHoldPolls;
            motion.Point = point;
            motion.Poll = _poll;
            _motion[physical] = motion;
            return motion;
        }

        // Removes every fact, or only those this poll did not refresh.
        private void Retire(ConvaiCharacter character, Dictionary<ConvaiWorldObject, Fact> facts, bool all)
        {
            _staleFacts.Clear();
            foreach (KeyValuePair<ConvaiWorldObject, Fact> pair in facts)
            {
                if (!all && pair.Value.Poll == _poll) continue;
                if (character) character.DynamicContext.RemoveState(pair.Value.Key);
                _staleFacts.Add(pair.Key);
            }
            foreach (ConvaiWorldObject item in _staleFacts) facts.Remove(item);
        }

        // Half-metre bands up close, coarser further out.
        private static float BandStep(float metres) => metres < 5f ? .5f : metres < 10f ? 1f : 5f;

        private static float Band(float metres)
        {
            float step = BandStep(metres);
            return Mathf.Max(step, Mathf.Round(metres / step) * step);
        }

        // A group reports its nearest member and how many there are, so the model knows a name covers several.
        private static string Describe(in Fact fact, string observer)
        {
            string place = fact.Direction switch
            {
                0 => "in front of " + observer,
                1 => "to " + observer + "'s right",
                2 => "behind " + observer,
                _ => "to " + observer + "'s left"
            };
            string name = fact.Instances > 1 ? $"{fact.Name} (nearest of {fact.Instances})" : fact.Name;
            return name + ": " + fact.Distance.ToString("0.#", CultureInfo.InvariantCulture) + " m " + place + "; " +
                   (fact.Visible ? "visible to " : "hidden from ") + observer + "; " + (fact.Moving ? "moving" : "stationary");
        }

        private sealed class Owned
        {
            public readonly Dictionary<ConvaiWorldObject, Fact> Facts = new();
            public int Poll;
        }

        private struct Fact
        {
            public string Key, Name;
            public float Distance;
            public int Direction, Poll, Instances;
            public bool Visible, Moving;
        }

        private struct Motion
        {
            public Vector3 Point;
            public int Poll, MovingUntil;
        }

        // Sorts visible objects first, then nearest.
        private struct Candidate : IComparable<Candidate>
        {
            public ConvaiWorldObject Item;
            public Vector3 Point;
            public float Distance;
            public bool Visible, Moving;
            public int Instances;

            public int CompareTo(Candidate other) =>
                Visible != other.Visible ? Visible ? -1 : 1 : Distance.CompareTo(other.Distance);
        }
    }
}
