// 与 YooAsset 2.3.19 的寻址接口对齐，供离线编译与地址测试共用。
namespace YooAsset.Editor
{
    public struct AddressRuleData { public string AssetPath; public string CollectPath; }
    public interface IAddressRule { string GetAssetAddress(AddressRuleData data); }
}
