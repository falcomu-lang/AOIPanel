using System;

namespace CameraCaptureApp.Services
{
    internal interface IMeterWheelControl : IDisposable
    {
        bool IsInitialized {get;}
        void Open(byte card,byte multiple,int increment,ushort width,bool reverse,Lsi8181ExtensionCompareChannel[] channels);
        void Close();
        int ReadEncoder();
        int ReadCompare();
        void SetEncoder(int value);
        void SetCompare(int value);
        void SetCmpOutWidth(ushort width);
        void SetCompareIncrement(int increment);
        void SetMultipleRate(byte multiple);
        void SetReverseDirection(bool reverse);
        bool[] ReadExtensionCompareStatus();
        void ApplyExtensionCompareChannels(Lsi8181ExtensionCompareChannel[] channels);
    }
}
