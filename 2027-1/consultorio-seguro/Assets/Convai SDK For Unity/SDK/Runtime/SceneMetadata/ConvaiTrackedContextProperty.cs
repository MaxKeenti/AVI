using System;
using UnityEngine;

namespace Convai.Runtime.SceneMetadata
{
    /// <summary>
    ///     Designer-authored tracked property on a world object. Characters start with its initial value;
    ///     <see cref="ConvaiWorldObject.SetTrackedPropertyValue" /> is the only runtime write.
    /// </summary>
    [Serializable]
    public sealed class ConvaiTrackedContextProperty
    {
        [SerializeField] private string _propertyName = string.Empty;
        [SerializeField] private string _initialValue = string.Empty;

        public string PropertyName => _propertyName ?? string.Empty;
        public string InitialValue => _initialValue ?? string.Empty;
    }
}
