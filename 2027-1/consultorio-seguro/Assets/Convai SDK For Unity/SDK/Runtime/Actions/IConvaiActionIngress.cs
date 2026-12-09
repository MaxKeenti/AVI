namespace Convai.Runtime.Actions
{
    /// <summary>An attributed character's action intake, independent of protocol routing.</summary>
    internal interface IConvaiActionIngress
    {
        ConvaiActionIntake ActionIntake { get; }
    }
}
