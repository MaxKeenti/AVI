using Convai.Shared.Compatibility;
using System.Collections.Generic;
using UnityEngine;
using Convai.Runtime.Actions;

namespace Convai.Runtime.SceneMetadata
{
    /// <summary>A logical scene object with several physical instances. Distinct from action tour groups.</summary>
    [DisallowMultipleComponent, RequireComponent(typeof(ConvaiWorldObject)), AddComponentMenu("Convai/Logical Object Group")]
    public sealed class ConvaiLogicalObjectGroup : MonoBehaviour
    {
        private static readonly List<ConvaiLogicalObjectGroup> Groups = new();
        [ConvaiInspectorSection("Physical Members"), Tooltip("Physical objects represented by the group's World Object name and description.")]
        public List<ConvaiWorldObject> Members = new();
        private ConvaiWorldObject _metadata;
        public ConvaiWorldObject Metadata => _metadata ? _metadata : _metadata = GetComponent<ConvaiWorldObject>();
        private int _membershipHash;

        private void OnValidate() => NotifyMembershipChanged();
        private void OnEnable() { if (!Groups.Contains(this)) Groups.Add(this); NotifyMembershipChanged(); }
        private void OnDisable() { Groups.Remove(this); ConvaiSceneObjectProjection.NotifyChanged(); }
        public void NotifyMembershipChanged() { _membershipHash = MembershipHash(); ConvaiSceneObjectProjection.NotifyChanged(); }
        internal static void PollMembership()
        {
            foreach (ConvaiLogicalObjectGroup group in Groups)
                if (group && group._membershipHash != group.MembershipHash()) group.NotifyMembershipChanged();
        }
        private int MembershipHash()
        {
            unchecked
            {
                int hash = 17;
                foreach (ConvaiWorldObject member in Members) hash = hash * 31 + (member && member.isActiveAndEnabled ? ConvaiObjectId.Of(member).GetHashCode() : 0);
                return hash;
            }
        }
        public bool HasActiveMembers
        {
            get { foreach (ConvaiWorldObject member in Members) if (member && member.isActiveAndEnabled) return true; return false; }
        }
        internal int ActiveMemberCount
        {
            get { int count = 0; foreach (ConvaiWorldObject member in Members) if (member && member.isActiveAndEnabled) count++; return count; }
        }
        public ConvaiWorldObject ClosestMember(Vector3 observer)
        {
            ConvaiWorldObject best = null;
            float distance = float.PositiveInfinity;
            foreach (ConvaiWorldObject member in Members)
            {
                if (!member || !member.isActiveAndEnabled) continue;
                float candidate = (ConvaiSceneObjectProjection.AimPoint(member.gameObject) - observer).sqrMagnitude;
                if (candidate < distance) { distance = candidate; best = member; }
            }
            return best;
        }
        public static ConvaiLogicalObjectGroup ForMember(ConvaiWorldObject metadata)
        {
            foreach (ConvaiLogicalObjectGroup group in Groups) if (group && group.isActiveAndEnabled && group.Members.Contains(metadata)) return group;
            return null;
        }
    }
}
