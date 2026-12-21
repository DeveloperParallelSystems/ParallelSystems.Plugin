using System;

namespace ParallelSystemsPlugin.Helpers
{
    public static class EndPrepPipeSurfaceMatcher
    {
        // All lengths use the same units. Only the lateral surface of a straight pipe qualifies.
        public static bool IsMatch(
            (double X, double Y, double Z) point,
            (double X, double Y, double Z) direction,
            (double X, double Y, double Z) start,
            (double X, double Y, double Z) end,
            double radius, double tolerance)
        {
            double ax = end.X - start.X, ay = end.Y - start.Y, az = end.Z - start.Z;
            double length = Math.Sqrt(ax * ax + ay * ay + az * az);
            if (!(length > 0) || !(radius > 0) || !(tolerance > 0)) return false;
            ax /= length; ay /= length; az /= length;
            double px = point.X - start.X, py = point.Y - start.Y, pz = point.Z - start.Z;
            double along = px * ax + py * ay + pz * az;
            if (!(along > 0 && along < length)) return false;
            double rx = px - along * ax, ry = py - along * ay, rz = pz - along * az;
            double radial = Math.Sqrt(rx * rx + ry * ry + rz * rz);
            if (!(radial > 0) || !(Math.Abs(radial - radius) <= tolerance)) return false;

            // The connector must face into the header. Allow inclined branches, but reject
            // tangential and outward-facing connectors (including the branch's other end).
            double axialDirection = direction.X * ax + direction.Y * ay + direction.Z * az;
            double dx = direction.X - axialDirection * ax;
            double dy = direction.Y - axialDirection * ay;
            double dz = direction.Z - axialDirection * az;
            double transverse = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            double magnitude = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z);
            return transverse > magnitude * 1e-6 &&
                -(dx * rx + dy * ry + dz * rz) / (transverse * radial) >= 0.99;
        }
    }
}
