
using System;
using System.Runtime.InteropServices;

using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace PseudoVR_Server.Network.Capture
{
    internal sealed class D3D11CaptureDevice : IDisposable
    {
        public ID3D11Device NativeDevice { get; }
        public IDirect3DDevice WinRTDevice { get; }

        private bool _disposed;

        private D3D11CaptureDevice(
            ID3D11Device nativeDevice,
            IDirect3DDevice winRTDevice)
        {
            NativeDevice = nativeDevice;
            WinRTDevice = winRTDevice;
        }

        public static D3D11CaptureDevice Create()
        {
            // Tworzymy natywne urządzenie Direct3D 11.
            ID3D11Device nativeDevice =
                D3D11.D3D11CreateDevice(
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    FeatureLevel.Level_11_1,
                    FeatureLevel.Level_11_0
                );

            IDirect3DDevice? winRTDevice = null;

            try
            {
                // Pobieramy interfejs DXGI urządzenia.
                using IDXGIDevice dxgiDevice =
                    nativeDevice.QueryInterface<IDXGIDevice>();

                // Tworzymy obiekt WinRT na podstawie IDXGIDevice.
                int hr = CreateDirect3D11DeviceFromDXGIDevice(
                    dxgiDevice.NativePointer,
                    out IntPtr devicePointer
                );

                Marshal.ThrowExceptionForHR(hr);

                if (devicePointer == IntPtr.Zero)
                    throw new InvalidOperationException(
                        "Direct3D11 device conversion returned null."
                    );

                try
                {
                    winRTDevice =
                        MarshalInterface<IDirect3DDevice>.FromAbi(
                            devicePointer
                        );
                }
                finally
                {
                    Marshal.Release(devicePointer);
                }

                return new D3D11CaptureDevice(
                    nativeDevice,
                    winRTDevice
                );
            }
            catch
            {
                winRTDevice?.Dispose();
                nativeDevice.Dispose();

                throw;
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            WinRTDevice.Dispose();
            NativeDevice.Dispose();
        }

        [DllImport(
            "d3d11.dll",
            EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice",
            ExactSpelling = true,
            CallingConvention = CallingConvention.StdCall
        )]
        private static extern int CreateDirect3D11DeviceFromDXGIDevice(
            IntPtr dxgiDevice,
            out IntPtr graphicsDevice
        );
    }
}
