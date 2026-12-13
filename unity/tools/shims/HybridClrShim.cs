// HybridCLR.Runtime 最小形状桩：使 AIFramework.Boot.AOT 可在无 Unity 环境下通过编译校验。
#nullable enable

namespace HybridCLR
{
    public enum HomologousImageMode
    {
        Consistent = 0,
        SuperSet = 1
    }

    public enum LoadImageErrorCode
    {
        OK = 0,
        BAD_IMAGE = 1,
        NOT_IMPLEMENT = 2,
        AOT_ASSEMBLY_NOT_FIND = 3,
        HOMOLOGOUS_ONLY_SUPPORT_AOT_ASSEMBLY = 4,
        HOMOLOGOUS_ASSEMBLY_HAS_LOADED = 5
    }

    public static class RuntimeApi
    {
        public static LoadImageErrorCode LoadMetadataForAOTAssembly(byte[] dllBytes, HomologousImageMode mode)
        {
            return LoadImageErrorCode.OK;
        }
    }
}
