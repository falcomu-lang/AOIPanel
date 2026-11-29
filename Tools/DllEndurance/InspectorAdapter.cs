using AoiEndurance;
using VisionAutoIntegration;

namespace EnduranceIntegration
{
    // In the real template call Run("VisionAuto") after its original startup checks.
    public static class InspectorAdapter
    {
        public static int Run(string provider)
        {
            return Run(provider,null);
        }

        public static int Run(string provider,System.Action<int,int,int> prepare)
        {
            return Worker.Run(provider, () => Inspector.CoreVersion, (recipe,device) =>
            {
                var inspector = new Inspector(recipe,device);
                return (pixels,shape) =>
                {
                    var value=inspector.InspectRaw(pixels,shape.Width,shape.Height,shape.Stride,shape.Channels);
                    if (object.ReferenceEquals(value,null)) return null;
                    return new Verdict {Pass=value.Pass,Grade=value.Grade,Error=value.Error};
                };
            },prepare);
        }
    }
}
