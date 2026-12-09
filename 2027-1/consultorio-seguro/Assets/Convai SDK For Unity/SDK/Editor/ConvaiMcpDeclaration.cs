using System;

namespace Convai.Editor
{
    /// <summary>Identifies a request's tool without depending on the optional Pipeline assembly.</summary>
    [AttributeUsage(AttributeTargets.Class)]
    internal sealed class ConvaiMcpToolAttribute : Attribute
    {
        public ConvaiMcpToolAttribute(string id) => Id = id;
        public string Id { get; }
        public double ClientTimeoutSeconds { get; set; }
    }

    /// <summary>
    ///     Wire facts that CLR properties cannot express. Defaults stay in property initializers;
    ///     limits describe the existing tool validation and do not add binder validation.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    internal sealed class ConvaiMcpParameterAttribute : Attribute
    {
        public bool Required { get; set; }
        public Type ChoiceType { get; set; }
        public string[] Choices { get; set; }
        public double Minimum { get; set; } = double.NaN;
        public double Maximum { get; set; } = double.NaN;
        public bool Excluded { get; set; }
    }
}
