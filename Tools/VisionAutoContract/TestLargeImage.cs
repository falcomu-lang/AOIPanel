using System;

namespace VisionAuto.Core
{
    // Offline test double, also compiled alone as the compiler reference in the deployment test.
    public static class LargeImage
    {
        public static bool Initialized {get;private set;}
        public static void RaiseOpenCvIoLimit()
        {
            if(Initialized)throw new InvalidOperationException("duplicate initialization");
            Initialized=true;
        }
    }
}
