namespace Convai.Editor.AI
{
    internal static partial class ConvaiMcpTools
    {
        public static object TraceRuntimeEvents(ConvaiRuntimeTraceRequest request) =>
            ConvaiRuntimeEventTrace.Execute(request);
    }
}
