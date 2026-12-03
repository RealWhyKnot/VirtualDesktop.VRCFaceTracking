using System;
using System.Runtime.InteropServices;
using VRCFaceTracking.Core.Types;

namespace VirtualDesktop.FaceTracking
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Quaternion
    {
        #region Static Fields
        public static readonly Quaternion Identity = new Quaternion(0.0f, 0.0f, 0.0f, 1.0f);
        private const double Epsilon = 1e-6;
        #endregion

        #region Fields
        public float X;
        public float Y;
        public float Z;
        public float W;
        #endregion

        #region Constructor
        public Quaternion(float x, float y, float z, float w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }
        #endregion

        #region Methods
        public Vector2 Cartesian()
        {
            if (!float.IsFinite(X) || !float.IsFinite(Y) || !float.IsFinite(Z) || !float.IsFinite(W))
            {
                return Vector2.zero;
            }

            double normSq = (double)X * X + (double)Y * Y + (double)Z * Z + (double)W * W;
            if (normSq <= Epsilon * Epsilon)
            {
                return Vector2.zero;
            }

            double invNorm = 1.0 / Math.Sqrt(normSq);
            double x = X * invNorm;
            double y = Y * invNorm;
            double z = Z * invNorm;
            double w = W * invNorm;

            double forwardX = -2.0 * (x * z + w * y);
            double forwardY = -2.0 * (y * z - w * x);
            double forwardZ = -(w * w - x * x - y * y + z * z);

            double negForwardZ = -forwardZ;
            double horizontal = Math.Sqrt(forwardX * forwardX + forwardZ * forwardZ);

            float yaw = Math.Abs(negForwardZ) > Epsilon ? (float)(forwardX / negForwardZ) : 0f;
            float pitch = horizontal > Epsilon ? (float)(forwardY / horizontal) : 0f;

            if (!float.IsFinite(yaw) || !float.IsFinite(pitch))
            {
                return Vector2.zero;
            }

            return new Vector2(yaw, pitch);
        }
        #endregion
    }
}