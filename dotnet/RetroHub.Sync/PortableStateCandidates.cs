namespace RetroHub.Sync;

// These shipped cores have corresponding native format readers. This permits a
// user-requested attempt, NOT automatic resume or a promise of compatibility.
// Keep the fingerprints exact: a rebuilt core must be reviewed before inclusion.
internal static class PortableStateCandidates
{
    private static readonly string[] Ps2 = [
        // Settings-schema/profile builds; native state serializers unchanged.
        "3c69599ee2f29ebab0f3e4a93d98971a5ef7d5591da5624780e30a42201bc99d",
        "920fd3b370e00c3bb288487549106cf7ff91f8f7f51e76bed67cce09bf83d178",
        // Graphics-bridge builds: readers unchanged; manual format checks only.
        "d0091f5d685e8bd72505e5d82b44f4b7455bf4bf41a4f8aec2083519b5966f3e",
        "8bdecc717dfcb636b14805b3b604db1d24c45a086f675c9652d842f3d9f7f9a0",
        "db7bff7448fc09b386fb3e2a0e584ccdec85c2bc2949b88375eeb259e255ad9a",
        "c4595cdf0f2d625a3d5040561dad3c1ee3277969919423c9ea5f1c6731a353d5",
        "b7bc88fd879689f6ddb27e2c669436b07ce2da255c44b4de17ce285c7e794707",
        "56422eff167ac4aed4802823d9d4325e83f8931b83478fb63b2a5f17d89f97ef"];
    private static readonly string[] Psp = [
        // Android focus suspension only; state serializers unchanged. Manual checks.
        "5f7d4d983b077742faab36c1da072ad0cb5106ee740b2ba7db9ec65dca991472",
        // Embedded renderer guards and startup resolution; serializers unchanged.
        "0569e976041ffaa2123ad53394b184885ce3a31fddc6a35eb177360f37578942",
        "825c9eed62dfdc28d120da822a5ab12b2d07eaad37d0094c94297aacdf409548",
        "ad729c88155e49c8b2eb7b57edb4f38d451e39ce0429dcccd2bd399f6360125c",
        "2a83d8d3e2ee40e8010d9fcc39256e767542ec2c3f44c37f2af140ff97de2ba7",
        "0bcef33e2a1a53a91e6d8a67afd4efdcaac8ce5d713833ca0da6014713a9e637",
        "8664c7287a99cb9c3b2ae48dd0cc667b5f0b9effb145dc98ac589fd671a99a72",
        "886b8868e9a7da7a80cb6619a3fd307b31b64940aa90067276ae76b8aed5812b",
        "f24686e1ca70e916c682dc3b1443fd384766dc300634b61fe6cdf10203e86da4",
        "8616373ee36a925fd36353497ceb6ca01b5612a218d8fd3e9c09b0d241a123b0",
        // Android Vulkan pipeline builds. Keep manual restore available across the update.
        "817e5cb5088b00163d726756140ddb661b6cede2b2550362e69aad2cd481067f",
        "8a5a960441d3ff0ae6958a1547e5e704296c1eb2b655d4e4deed301f01509bee"];
    private static readonly string[] Dolphin = [
        "bccf3556e90cba2e8bfdb65b2f520c8ebcd4a30fcb0e035169fcc64585afb233",
        "5f5e589574fd824fb936d1d2381331301f8f91cb70bd9dd9d55fccb5252652f4",
        "5d8d7136078438104d159715e30cab09a4363ce9ea487e25ebaf78a1997f6b98",
        "af004d49f531bd0b1d6b4b787ea2a1e3c932eaf2509f09a3787f06c50c02e7dc",
        "6d678c11d18fafc11deeb3586db9ad0b27a815e140dfd7d3dce463f90140a52e",
        "c6ebd623c6a00e1aa3e735d177fdfd07af7c62d38dec987784bdd04705f4fe91",
        "0ce7967d84affbc1e83dc9d03c49576df2efbc996ac6b02f69425d02c8a9e38b"];

    internal static bool SameFamily(EmulatorEngine left, EmulatorEngine right)
        => left == right || IsPs2(left) && IsPs2(right);

    private static bool IsPs2(EmulatorEngine engine)
        => engine is EmulatorEngine.ArmsX2 or EmulatorEngine.Pcsx2;

    internal static bool Allows(EmulatorEngine target, string build, GameStateRecord state)
    {
        if (!SameFamily(target, state.Engine)) return false;
        var builds = target switch
        {
            EmulatorEngine.ArmsX2 or EmulatorEngine.Pcsx2 => Ps2,
            EmulatorEngine.Ppsspp => Psp,
            EmulatorEngine.Dolphin => Dolphin,
            _ => []
        };
        return builds.Contains(build, StringComparer.Ordinal)
            && builds.Contains(state.CoreBuild, StringComparer.Ordinal);
    }
}
