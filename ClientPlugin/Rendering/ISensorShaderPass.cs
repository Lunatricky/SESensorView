namespace SESensorView.Rendering
{
    /// <summary>
    /// Extension interface for Phase 2 (War Thunder Sensor View DX11 pass:
    /// darkened/desaturated world + flat glowing team-colored grid silhouettes).
    /// </summary>
    internal interface ISensorShaderPass
    {
        bool IsActive { get; }
        void SetEnabled(bool enabled);
        void Dispose();
    }

    internal sealed class NullSensorShaderPass : ISensorShaderPass
    {
        public bool IsActive => false;
        public void SetEnabled(bool enabled) { }
        public void Dispose() { }
    }
}
