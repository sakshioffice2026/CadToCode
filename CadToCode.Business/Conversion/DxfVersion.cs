
namespace CadToCode.Business.Conversion
{
    public enum DxfVersion
    {
        Unknown = 0,
        AutoCad12,
        AutoCad2000,
        AutoCad2007,
        AutoCad2010,
        AutoCad2018
    }

    public static class DxfVersionMapping
    {
        public static bool TryToNetDxf(
            DxfVersion version,
            out netDxf.Header.DxfVersion result)
        {
            switch (version)
            {
                case DxfVersion.AutoCad2000:
                    result = netDxf.Header.DxfVersion.AutoCad2000;
                    return true;

                case DxfVersion.AutoCad2007:
                    result = netDxf.Header.DxfVersion.AutoCad2007;
                    return true;

                case DxfVersion.AutoCad2010:
                    result = netDxf.Header.DxfVersion.AutoCad2010;
                    return true;

                case DxfVersion.AutoCad2018:
                    result = netDxf.Header.DxfVersion.AutoCad2018;
                    return true;

                default:
                    result = default;
                    return false;
            }
        }
    }
}
