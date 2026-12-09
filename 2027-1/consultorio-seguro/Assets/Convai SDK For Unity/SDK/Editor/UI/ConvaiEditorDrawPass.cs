using System;

namespace Convai.Editor.UI
{
    /// <summary>One host's style setup, container scope and final measurement repaint.</summary>
    internal readonly struct ConvaiEditorDrawPass : IDisposable
    {
        private static int _depth;
        private readonly int _enclosing;
        private readonly Action _repaint;

        /// <summary>Pass a cached repaint delegate; disposal also runs when Unity exits the GUI early.</summary>
        internal static ConvaiEditorDrawPass Begin(Action repaint) => new(repaint);

        private ConvaiEditorDrawPass(Action repaint)
        {
            ConvaiEditorStyles.EnsureStyles();
            _enclosing = ConvaiEditorFrame.EnterDrawScope();
            _repaint = repaint;
            _depth++;
        }

        /// <summary>Only the outer host consumes a width learned by it or a hosted inspector.</summary>
        public void Dispose()
        {
            ConvaiEditorFrame.ExitDrawScope(_enclosing);
            if (--_depth == 0 && ConvaiEditorFrame.ConsumeMeasurementChange()) _repaint?.Invoke();
        }
    }
}
