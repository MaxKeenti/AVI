using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using UnityEngine;

namespace Convai.Runtime.Core.DependencyInjection
{
    /// <summary>
    ///     Registry through which scene-level SDK components receive the active manager's
    ///     <see cref="IConvaiSceneServices" />.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A component registers in <c>OnEnable</c> and unregisters in <c>OnDisable</c>. If a manager is attached
    ///         it is injected at once; otherwise it waits and is injected when the manager attaches at the end of its
    ///         <c>Awake</c>. A manager that replaces another one injects every registered component again, so a
    ///         component can be injected more than once and must treat a repeat with the same services as a no-op.
    ///         When the attached manager is destroyed, components receive <see cref="ConvaiSceneServices.Empty" />.
    ///     </para>
    ///     <para>
    ///         Components under a <c>ConvaiCharacter</c> take <see cref="IConvaiCharacterDependencies" /> from their
    ///         character instead.
    ///     </para>
    /// </remarks>
    internal static class ConvaiSceneComponents
    {
        private static readonly List<IInjectable<IConvaiSceneServices>> Registered = new();

        /// <summary>The attached manager's services, or null while no manager is attached.</summary>
        internal static IConvaiSceneServices Services { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Reset()
        {
            Registered.Clear();
            Services = null;
        }

        internal static void Register(IInjectable<IConvaiSceneServices> component)
        {
            if (component == null || Registered.Contains(component)) return;

            Registered.Add(component);
            if (Services != null) Inject(component, Services);
        }

        internal static void Unregister(IInjectable<IConvaiSceneServices> component) => Registered.Remove(component);

        /// <summary>Makes <paramref name="services" /> current and injects every registered component.</summary>
        internal static void Attach(IConvaiSceneServices services)
        {
            Services = services ?? throw new ArgumentNullException(nameof(services));
            Registered.RemoveAll(IsDestroyed);
            foreach (IInjectable<IConvaiSceneServices> component in Registered.ToArray())
                Inject(component, services);
        }

        /// <summary>
        ///     If <paramref name="services" /> are current, clears them and injects <see cref="ConvaiSceneServices.Empty" />
        ///     so registered components unbind from the departing manager.
        /// </summary>
        internal static void Detach(IConvaiSceneServices services)
        {
            if (services == null || !ReferenceEquals(Services, services)) return;

            Services = null;
            Registered.RemoveAll(IsDestroyed);
            foreach (IInjectable<IConvaiSceneServices> component in Registered.ToArray())
                Inject(component, ConvaiSceneServices.Empty);
        }

        private static bool IsDestroyed(IInjectable<IConvaiSceneServices> component) =>
            component is UnityEngine.Object unityObject && unityObject == null;

        private static void Inject(IInjectable<IConvaiSceneServices> component, IConvaiSceneServices services)
        {
            try
            {
                component.InjectDependencies(services);
            }
            catch (Exception ex)
            {
                ConvaiLogger.Error($"Failed to inject {component.GetType().Name}: {ex.Message}",
                    LogCategory.Bootstrap);
            }
        }
    }
}
