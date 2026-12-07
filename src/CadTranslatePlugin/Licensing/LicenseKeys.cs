namespace CadTranslatePlugin.Licensing
{
    /// <summary>
    /// 产品公钥与产品标识。
    /// 公钥由 LicenseTool 生成密钥对后嵌入（私钥由销售方自留，绝不入库）。
    /// 客户机器上的插件只能用公钥验签，无法伪造激活码。
    /// </summary>
    public static class LicenseKeys
    {
        /// <summary>本产品唯一标识（与销售端 LicenseTool 默认产品一致）。</summary>
        public const string ProductId = RsaLicense.DefaultProduct;

        /// <summary>嵌入的 RSA 公钥（生成自 LicenseKeys\CadTranslatePlugin_public.xml）。</summary>
        public const string PublicKey =
            "<RSAKeyValue><Modulus>py/9M64EhwrrCHa+ytwOlSzngAfRbJNApD+M5li0Q1y7TCq9V8yFpGGmbnu7qJIs6wVZN+7TlEA0m0RiPxi0MojVPSMq3XW+6ofJF0FibkJZ4cJDAG37UVwgA271eKf+F0Chav2pcv/DC5k61A1bBzsm3YZ6GzXI/DKKSw0aY0QCIcl1UChyTPpQKNPR8/sYToWTfAHjrdMAwV6sWfmy/JonAUVhzAussHot+Nr6QdmGREEsvBT0CFQYRNbnyjqJjJtqabjhUddgBBqrst7mk/tYhN+t7eIc2IrBc7jAR2pdCQfpQ56uto4vqgkZ5mbPjVWUH3oG2a/nKBYAMaTdOQ==</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
    }
}
