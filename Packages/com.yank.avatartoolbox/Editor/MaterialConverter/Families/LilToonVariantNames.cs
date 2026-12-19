using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace YanK.MaterialConverter
{
    /// <summary>What the shaders of a lilToon variant are called (q4 §2.1). A variant has the same shaders as lilToon itself under names of its own: "Hidden/lilToonCutout" is "Hidden/{container}/Cutout".
    /// A shader is called by its container and the name of its file, which is the same in every variant.</summary>
    internal static class LilVariantNames
    {
        public const string Ssao = "lilToon/lilSSAO", Ssrt = "lilSSRT", SsrtGtao = "lilSSRT/GTAO", SsrtRtao = "lilSSRT/RTAO", Pcss = "PCSS4VRC/PCSS4lilToon", Mcr = "Macaron", McrPcss = "Macaron/PCSS",
            FresnelAlphaEx = "lilToon_FresnelAlphaEx", Ntc = "CucumberWorks/NTC";

        static readonly Dictionary<string, string> s_files = new Dictionary<string, string>(), s_names = new Dictionary<string, string>();

        static LilVariantNames()
        {
            // "~" = the name starts with Hidden/.
            void Add(string file, string name) { s_names[file] = name; s_files[name.TrimStart('~')] = file; }
            foreach (var (head, group) in new[] { ("lts", ""), ("lts_tess", "Tessellation/"), ("lts_aotess", "AOTessellation/"), ("ltsl", "Lite/") })
                foreach (var (body, name) in new[] { ("", "Opaque"), ("_cutout", "Cutout"), ("_trans", "Transparent"), ("_onetrans", "OnePassTransparent"), ("_twotrans", "TwoPassTransparent") })
                {
                    Add(head + body, "~" + group + name);
                    Add(head + body + "_o", "~" + group + name + "Outline");
                }
            // These two are not hidden, and not called "Opaque".
            s_files.Remove("Opaque"); s_files.Remove("Lite/Opaque");
            Add("lts", "lilToon"); Add("ltsl", "lilToonLite");
            foreach (string pair in new[]
            {
                "lts_oo [Optional] OutlineOnly/Opaque", "lts_cutout_oo [Optional] OutlineOnly/Cutout", "lts_trans_oo [Optional] OutlineOnly/Transparent",
                "lts_furonly [Optional] FurOnly/Transparent", "lts_furonly_cutout [Optional] FurOnly/Cutout", "lts_furonly_two [Optional] FurOnly/TwoPass", "lts_fakeshadow [Optional] FakeShadow",
                "lts_overlay [Optional] Overlay", "lts_overlay_one [Optional] OverlayOnePass", "ltsl_overlay [Optional] LiteOverlay", "ltsl_overlay_one [Optional] LiteOverlayOnePass",
                "lts_fur ~Fur", "lts_fur_cutout ~FurCutout", "lts_fur_two ~FurTwoPass", "lts_ref ~Refraction", "lts_ref_blur ~RefractionBlur", "lts_gem ~Gem", "lts_face_denoise ~[Optional] Face Denoise",
                "ltsmulti lilToonMulti", "ltsmulti_o ~MultiOutline", "ltsmulti_ref ~MultiRefraction", "ltsmulti_fur ~MultiFur", "ltsmulti_gem ~MultiGem"
            }) Add(pair.Substring(0, pair.IndexOf(' ')), pair.Substring(pair.IndexOf(' ') + 1));
            foreach (string group in new[] { "", "lite_", "tess_", "aotess_" })
                foreach (string body in new[] { "opaque", "cutout", "transparent" }) Add("ltspass_" + group + body, "~ltspass_" + group + body);
        }

        /// <summary>Only holds the passes of others, never on a material.</summary>
        public static bool IsPassShader(string file) => file.StartsWith("ltspass", StringComparison.Ordinal);

        public static string NameOf(string container, string file) => s_names.TryGetValue(file, out string name) ? name[0] == '~' ? "Hidden/" + container + "/" + name.Substring(1) : container + "/" + name : null;

        /// <summary>False for lilToon itself and for names that follow no rule. The shaders of others can have such a name too ("UnityChanToonShader/Cutout"), so it only counts with lilToon's properties.</summary>
        public static bool TryParse(string shader, out string container, out string file)
        {
            container = file = null;
            if (shader == null || LilToonFamily.Own.Any(v => v.shaderName == shader)) return false;
            string name = shader.StartsWith("Hidden/", StringComparison.Ordinal) ? shader.Substring(7) : shader;
            int last = name.LastIndexOf('/'), before = last > 0 ? name.LastIndexOf('/', last - 1) : -1;
            // The longer ending first: "…/Lite/Cutout" also ends in "/Cutout".
            foreach (int at in new[] { before, last })
            {
                if (at <= 0 || !s_files.TryGetValue(name.Substring(at + 1), out file)) continue;
                container = name.Substring(0, at);
                return true;
            }
            if (last <= 0) return false;
            // Older ones, written as whole shaders: something in front of lilToon's own name.
            string own = name.Substring(last + 1);
            file = LilToonFamily.Own.FirstOrDefault(v => v.shaderName.Substring(v.shaderName.LastIndexOf('/') + 1) == own)?.id;
            if (file != null) container = name.Substring(0, last);
            return file != null;
        }

        // ── GUIDs, for materials whose shader is gone (q4 appendix A) ──

        static readonly string[] s_columns = { Ssao, Ssrt, SsrtGtao, SsrtRtao, Pcss, Mcr, FresnelAlphaEx };

        static readonly string[] s_guids =
        {
            "lts b4abb77e332184741ac6c61f8769d004 9ade159f7182bde41b8bfbb7faab1344 832271f8ccda4591bb996c4116010692 6e267f2503cd44f1a8455dfb09b37974 c756d41e33a20024c987b12aba93ecc1 c646239678daf4f4db4d6d0b65b543b7 ab110ab74b2670f43b01b557ef8a1fa5",
            "lts_aotess - - 9efcb08231b4be34dbd6fa23ebe654a6 b98cc7ba72e53174c880c4b4d91fdc00 - - -",
            "lts_aotess_cutout - - b80c1c60eb27d6e4cb8f4306262a627c ca875ded3aa725647b9ca06b69f58898 - - -",
            "lts_aotess_cutout_o - - 78a141bf5e53c9c4999e8c98407c9788 81554f721c576944f9575b43b848e00c - - -",
            "lts_aotess_o - - 19ae8232761bc8d47af4186fc60be64c bf0cff7715784284fa5ea222287371a3 - - -",
            "lts_aotess_onetrans - - 79c3a161ee7890a4aae298d45f0cbad7 4fea2b5751b125044b2e54a2a61d7a82 - - -",
            "lts_aotess_onetrans_o - - 36e6fcdae6e2d794fa256ef295719f08 ee8c0c7920e0b3747a1e632c68e5c1cf - - -",
            "lts_aotess_trans - - 3ddfaea9340f9a541bc68d43ae81c0f6 0aa25cbba5c7b734084b4a494639635a - - -",
            "lts_aotess_trans_o - - 74ec83fb6f803af4ca229344cd03a65d 4f27cf64b54f28e41b7767b3980b49a9 - - -",
            "lts_aotess_twotrans - - 607571aefa31e1541b60619eb550c6be 82efd83bbc76d5442a98130c5c9a079f - - -",
            "lts_aotess_twotrans_o - - 54cc66e7e8236904485687bb9fafc33d ae9a6bfc0bf5b3e45a669dc8843f4c7b - - -",
            "lts_cutout 1bc9059d2ebc0c647ab9575ae5301d91 fad99e56dde2b07459afcbf71fd40e07 18ed37d42290478a9439ff539fa18508 ef4cb3f090334e759fbdcbedc697c1a1 20847c85d951842469d371a3fbe06094 067e2e97ab978db468679406538260b3 a84fe6e923788e241960316e228ba01a",
            "lts_cutout_o fa2a08af8a8b9824fb0bdfa11b99e7c0 7f85d6d41ef5b3c44a8d13d7ea8fc01e 8c3de1a98bc249d7bfe048ecbf5a9fae f38d65e1f4604a05ba9d0b6171a1f396 70cad98e3c8d7f54fbf736e631f75d47 62dbde5c664fb6248ae3dfb18d9adfbd a30d8ebe1448ce644b46a237f3870c70",
            "lts_cutout_oo d71d0d1208764404e9ee16310d838162 d585fd5e849acda40b560767398261c3 491e4a6247fa4c15999647fb4510520c 31ee7242623a41419ec023a7be0854e0 - 5609642455b37bf499c2c4524c7adc33 f26a09e5ddf30204fba0591c5a35a5fd",
            "lts_face_denoise - - aa4383333b4c47bc90dbfe8a9c3011da e54f7ed4471d4960beccbafeda3458ab - - -",
            "lts_fakeshadow d70c47a5fd85b8a44889317ddc8887e9 0d043e75050c69c4eb9b53047204dd9e 3c4509bab54b471db1d54d944a3c6ef3 6a82300e83bb43cb905b7b3fb82e2a01 - 50bc597f8aae6fc4fab142f3600b4f6f 2c1ca8b019170b846b11bc933e6a3181",
            "lts_fur 587eaf6148e396c4a942e0148b230f3f fdc75be6884111844b078e828cc2cde5 8b6048ceb91c4482afd3a1db9b499d52 ae2810fbc00f46dab4721bd300dacbf3 676409d2e9c8c064bb6eea35bb6a472b c8a22da153bc07e43a6ef6030c9cd579 ad2a3439af121e743acaa282d4f5a86d",
            "lts_fur_cutout 2cd89630444478a41959dd88b9a31df3 920007384f2308347bda44fc347881c6 4140375f380b48b68b6548de56b370bf e755049e562c4ef694831569e907b8aa 4b582d695e5338742a39cd7ad563df5c 3d9e07e8d03f0784a8ca86e293f6c206 1a67a4e5e1a301e4aa92d22ebc2d10fe",
            "lts_fur_two f8ce9426c9134ff438e248f352317fae 9bae8b0caee38d14e96e611ae3eb3da0 7d70d59af4bb4be1915d7dfea4f0c1b4 831d2aaf8943471ab4ea6e4bd97c2e47 c40a1512a74b95c41b5fc68eb3ac7f7f 554d40d7ab4bfb24fa6c8b0575bf6899 25461db4aa847fa48b3239e0ff2174aa",
            "lts_furonly f70530752ffb90d4f83bb5f8d311bb31 d39c8424fcfdd4c43a745de3e81e8b90 2ba01dbd01464fa3bb202822ab55adcc c1f6d51b3d5d409b9751aa678dc98f01 - 0acf813bb9ba0b1418c4914630d983f3 5370b1993aabe534d962690a2d104521",
            "lts_furonly_cutout b8527f3e8615b9d4885db785a55fe394 0c3f038342afaca4683ec68cfb413383 3099f38fae9c40518f43d15a07f6aa5d 5d7b679b264f430db1ba84e1594d2e74 - 0744d535b4af3d042b57d939fe582a4c e32d5076531f38f4db48eee1cec31759",
            "lts_furonly_two 88d3cf624baadd14f9c874d08a889d80 e1d8de5d6d8f6804abe8d01dfe6c9e90 f1a211f898e940e6b3775e8cef4826bb 9bf940b2a2ca493f8a870efbe91f4b07 - d6d70c545609a6a4a83b5d8f70f4ac5f 382c1c7e0b0e26e45954ad055874d569",
            "lts_gem 11922d84eeb8c5c40b39c390b4cbda6d e0f9aad06de815144bfc1b3a460ccbba 901cd6eabf834b7da32b88f9bce861a6 d25186ba7ef0406ca19d992e0196a998 - 49554fd232bb8e348b15ce081cbb2824 88b9fd0f5aa61b647aa7c63cfa9a3d79",
            "lts_o 7c1de1c1ab6a8d44dbcd524fbfd59bce bd1ef5677d0539e4b8a871cf39b60b11 73de177d6b0e45aa93d3bb919ad1f226 93b26bce99a542e6885d25191928c94c cf39d66ef216e2c47b704b39fcfcbe80 a4b1266b3c27d4d4cb5dbb8fc94f2357 32f4badb0fe20274da91a851be387b3c",
            "lts_onetrans 76f7eeef851aade458a10b1f756865d9 0532ebb0dfae4b04497b90f558440a91 a3e3b792aff747dcb40debaee87dbc50 fd886a9a130c4e17914889ac526e9f33 9563505ad6d703e459729a6bd52ec023 b183d8fd4a6e07240903f1246bf3a950 bc29666b1e7c4644aa14492b6b462131",
            "lts_onetrans_o f6f553106e885704f94f93b505015e0c 1df853e6e5cfd54409047a3f81d8e609 f47c85b0dd074233ac9031f7778872ba 6705a0169f5d41e99e8f17c763480545 b7bfa57fdd1e80d4d94b8b10fe928ce9 eff52d69e67b17b40bd47018df2906fc bcd0f8f4f87ee064e85b36d03dab7bf8",
            "lts_oo 62e865d3369802b4e891bcef5dcdd7b6 6e0add687cd17f44eba3dab3a4c9bb0b 8d1c5be2fb0c47fb8ed05b70d76bf0f8 04fcb2ff6139451e8cb83acabfe726f0 - ae874609114f9984fa33ff1991cd75e7 dace8036a5b6b4c498b3e79b705b8042",
            "lts_overlay e19e0c761b0523849bd018b779f3ee4e 6cc0810475e493a47a6b4fa1b0cf2b19 02c82331d03d4045b3e7efde7bdfa5dc 66bc9561defe422b86539f0b2215167d - 0edafc852874b76428bdaf36a61b3415 2014268649a1bc44ab55e755b4d4044a",
            "lts_overlay_one 8408630b03c64514cab6679f0ea53eae c79ac596b5d23d1469bec824d344964a 8c68930c79a4478abfe28ce937ba695f e77f14c7b883468e83c0a7f2f8028747 - 0949a992736bcac47a70208b80976c6e 3353a1031b85c2d47ac42bcd800fddc0",
            "lts_ref 874e9a6b17d0eb74bae28385874ed2b7 1d8a9324959c7f44aa5ea4927ec1df0a ba71c0c2c89b4e88a5294ac3e150f2ad c4021ad78c1c4f649534a19a3546b9e2 - 4c06e6e4d21fd1041a05b9e1dbeaa20e 124878e5df4e45040896b448d9df077f",
            "lts_ref_blur 24350c7ec0ba0a04485ce27f12e2300b 94a0a9449121c43458da3b931ae31694 60f8d475df2f4818bd736b52ecb518f9 99ad02958c8e46d08a36da90c043822b - cba87f8bc2ab4854095710013539320d c9b5002ace31af74594e498d56448368",
            "lts_tess d4bb00ecc889cac46befbdcd1a44e484 67d678083c6ccc84f986c4d3a873a5a1 8e0958c431494fd2b3e58a481f3e52e5 8cf612159c8848a48dafa09ad66edbee d845c478d4e200544a115ca9f96440ea a53cdade5093eeb488230fa42bc8458b 54ec9ea1fb3435641815fdc405d0b18e",
            "lts_tess_cutout 70c0ba41729d4104393c41a2f8a75296 55249773f9cbbee4898a300cfdae5a2a feaefb8f23f8493ab12fc8d7a120e5d8 15c289c81cdb496ea338e53d9bf06ee4 7c6290ad84559094ca32b3bafe55c8df 1ce5c5bb62bea6a429e62a4ab3c860d4 c57b3e1e894490b48b86ef202a96f365",
            "lts_tess_cutout_o d11084276b3b18243ad6653bfc4ee503 e32e0a2adc0cb614b8e324689f663896 e35187b4991c4fd48d94a8a19508bb4e 2561ce5f3047425ea656ce7787427da4 38a069930359d784cab21c4465eb7cba 1f8dc27f1cb9ad340912f7c0ae694838 b7147b0eb3f09a449954fec9a2a8e547",
            "lts_tess_o ab6eea42fc3ef21418a263d311d7df1c 5ddd0757ec9fae7498b96057226508ed d5a5252334da4151bda9c7fe5b5a0b8a d66a3615ec024b2dbbff3fef0d45aaa6 71c1addd5f02f0c4c98337690158488b 191f145cbaa0ad044bf59e967b18a29a 20e7dcaae65c5af4a9f04543aeb437c4",
            "lts_tess_onetrans d91e12e43b557114a84a14f280f596f0 fd0f927a21f3d9c4bb2d2e1a325224fc 20680267405e445297cbb602f245cbff 9633231d1fa74796956483285428138e b04e76c52ed3fe64183413ab5b1e5aaa 0dac7ca3558e1a444b7ad85f3d5205c7 5d3e08cb46280de4680a3553c8fe5ece",
            "lts_tess_onetrans_o d2e6fc5f2d4bd97488a490076ec273e3 4b3b483cc16123641bb554d65d903772 8363d58f440d4e1da2c1ccbbb9819e2b 725deba5be3241d4a2d3dfddbb4572de 054f8de30284fbc40bf3fea2034d7a63 4cd8f4e50a1c0544b8f0e530e554e6f6 d0f14b0acc0b21c4c9ee18171b88e42a",
            "lts_tess_trans d05d844df2060c8488e90f658fcbea8c 94654257836a96342aa40f8b304fb97a 7c9183936504401cbfc26989d78e6988 1fc7c169dcec42c7aa2ec444eaff50b2 92c512c2da34f804d9407a0fac9e6712 fa8181f5311ae8540a55e96df3706199 f2576fea41da60546a2e9b2ef86aafa1",
            "lts_tess_trans_o 23a7286fd194ae346ae856c3ed386c23 d877ca7f3e1180c429048c7e9d4c4fc9 0c22c5329e2642329b670a1bf565bac3 8faa334c6361465abcb2f2790a5306d0 ccdb4fb51a154b547b1ae74cad6ce94f 73c00af3b5869a040bd5a86d32cd05f6 16cd50d5a5c032b44ad397c961407953",
            "lts_tess_twotrans 992e35baac1d79048a886e169cf4a88c d89107e1c5ed4674da30d32d0e6d65d9 534620543a2b4c68bf7d75af6c79db74 6a8114791e924c5985388bc06448c39e 8226b40579d1e8443aab0670f3c17b57 72f842816b68df146956f5fcf0f2f1a7 3b11b2a795243c34f8bc13397573399c",
            "lts_tess_twotrans_o 2dbd97eaa9e024e4eb2545eff9e5f421 2b0457d8ac17db2449702a77103c642a 9189a0b7544b4266b32df41c850843ee 50adceba101449b9b57990cee4b551d5 34dbdaa51b812f445a72bcc9fd05407b cd8fb9f47cb3b18449d58643f75a4912 e75b345851cdb614e92c022449232d2a",
            "lts_trans 3127a51789f850c4c8fb3eb6a2f5eb8f ba28babe03bc1a44e86fb19eb102273c 4cd0b49ac0dd4013b2da39186204a544 64fbdbdaccfa4601a6adb7c659a442e3 a3a25abe7c6dd764bb5439d96b51ca68 1b4c786429adc8541bf4fbe13ba339bb d5bb940badf37c1488081e92ad144922",
            "lts_trans_o 7897f7b84fb20924e8f0652882438730 71e90ddfe6b936b4ba157768095455af 5506891a69b94a9e87d942fa5c5de12c 8c828b02668745fab399b1842d1d5de9 a54e15c6c7e6cc64d9d08cdf2efdf986 af2df151335b1684da90b35bb958d8a0 990287ff0230cf14fb10ffbd1454460e",
            "lts_trans_oo ab27b1fa456d1d049964a8dd27080ff4 1fb78ba4dc3d3ba48bb14a56ea0a1115 c092431395be4916b74c9fd5cdf4159d d50567ffe75f43bb86344619ad1afba2 - fccee138afc19ea4089cad925ceb5612 55ae27e4ee398994294facd78d64fb42",
            "lts_twotrans abc476080565a00489ea5f7844d002cc 824ffb6c8a359ed4c8af06bde21792a3 70d0718eba264939944be4de9fa332bf 37afe0d3fd6545cc833e671c35192f9b e55e3b8d3d7328f4e98502eb75126918 b1c369037e7951a4d9363aede12d04d0 a39cbe8097f86bd46a8235b4f7543b18",
            "lts_twotrans_o b240b9801df00a744bc72715901cd33f 7186e7bea670d28469a95450908b9cc9 e587a4c781a84d32a7539e6fd727248d afe8a087ab094cf8a08dec589886ac3d 75a11b3372572b7428c9527bcb573c24 9b0c39138c68add4280f4cbdad16acab 79dbb8980a0966043a8f774856612c5c",
            "ltsl a3e53c1e669ee6146b51ca9b15d79962 702f5ccfc6f065b4b934e61bedd1a7a8 a42b100d70ee40c3afac1bfa00914e36 e0c817587f3847cd8020bff03e8d8f74 4a90d8afea4809246a262dd4545c1a38 9f277d7a573ba584895d93223eef483a 273765333f8dc1c43a75ffb3658f62b4",
            "ltsl_cutout d38076a53549a12418612f0d31737ca5 339cc2475b68d5642a712e6bd7291b04 d2de53dd77e3457e9e1a95c7a7c31cc4 6ca599babdd94bd69bd4eafc060d318f 85fda9a64de214f4bb35965a4a22f82e 1f75cc7caef1cc247ac31bd623844f06 d19559bb97f636b44bbfb44f36b5687c",
            "ltsl_cutout_o 3dd866cd9fa66574190f110e75e7845f ab80d42267ba43b4a8a1f2f2334340c6 f445d88338344652b7c1864a0021ff20 6b4f7f2b9bfc4842a2912867027a4963 c8183f59350e0e143945adbe6c35fa61 7bac940348cd79b40aaca47578c49708 45e39a620f018ef489485fe993a43cd9",
            "ltsl_o e986e0c37fb21d842a700ec6f9c97118 a21f127725789a548b07caa2c72a5058 3974ad95dab74f8cba1e91774e7929aa b326af4ef8c84b1291eb7bd2ca4a000b 3e9ec9db2e8ba894086d054354f0cd40 f37d45a7162c1a74cabbab21d6f1623b 561363edd75da7d41944710bf4a91039",
            "ltsl_onetrans b0bd6f675f821c14a8633cd88b61fb33 48801a34b55643742af9998bb0c1e4fd c4b3d865c1c54894bfda91af57ad4911 cb00ad5dc82b4fdcacbbb00e93a0c97a 2f31a6aa4c6916c4189444c55a3933b4 b6657d3751f8f0b40959ec41a288b5c2 be318caee00e8324c96f8aa30b522f40",
            "ltsl_onetrans_o 0873d76e6ad34794fb2fbb07f0d26765 13a0970dad726814f85b9c4d26248ad0 042fac053f98449f940af4c2256afa93 775cb64801764e858246094af7b7dac0 11a833b1e6fef4940bfda37ffa5a43d4 08e4de0a6fb841d409487357f8eb0a72 02e33014fc7dd9d49b057e293c73bab9",
            "ltsl_overlay 6dc833bee61d1494b8fe1021e672895f 1e608a9ef44d9db4aa5f2e9f2b0c1fd8 e2f5063ee286425ea0df1132984e8c59 85c82c4cfb254d298e58f8730ce0496f - 626c75ac7802bb1419c6f75b722b0496 8ac5ac3a3aa1b6a49a36e8d06ec43575",
            "ltsl_overlay_one c7417d6330f8ddd4ab65a2973eeba4cd abfd1d87f86046c4391d97ce0bfa35e6 88d9dae0b4a643bbbde39fc47f1fe179 833e06af88a246af9c2c74f6b4e3ed3e - 029b6397789fb784495b7e04e9d56668 b534b9c014199f54eb77f5f61ee7cd59",
            "ltsl_trans 753ca6389963eac4592925fa8fdd6c8d a449a03337c544d439f90d8d9baa9892 7aff8a3cf5de42bfa99fb3626d84e751 a5bd91e87f034566ad4721c729b9cd34 8dc74c0810b7dd04c820e32795207609 16650ba6517309040831bb139d3760df eea22759f31986a48ad199256b692c42",
            "ltsl_trans_o 858c681768f0ed94b85065251a9076eb fb033b5e082121047a7c8e9dbedf8659 13f28f0e29a0415c9b56fd88efb19bf0 fd418eacd39e473ab2da383dbfa53e81 6ffe934d24fceeb4d9dd179adca05019 c914d67e29301d44a9753495caf221f3 ffd0414eeb67cc34f884696c54453446",
            "ltsl_twotrans 273d75967dcee5a49aa6abc286172ae4 808142b8c159c6c40acbe1a3ae99dfcc 6992270b47a24f228c2857cb2cd257cb 89759e7987ce475a8c0ea92d206e1d4f 6eab4df7b802b0842b357286e286d971 141e3962b49d2314f9dd5d2916c6e385 48177e224a408b24d988f42c44c5da83",
            "ltsl_twotrans_o d23680464216a624a91ec15cf3eb6e02 9df0502a9d3bccb4c97d53e497532ac2 abafa7d9ff004f1aabafe0fff2a4ebef ef6175faf86b4f6881e9c0d590a55c64 fbf55b52c61d24e42902de76f785fd6a d0f282e971dbe084194fdfcb44b23ab7 3715e8399006ff84686e730f09eb1e67",
            "ltsmulti 5ac93027a8276fa4f8a149b236a368b4 4a4654c7d1095d14c8147c487454a5e8 b266ce8f96e7476e94dcee5d0dd32427 6d0fb1f4eb974d319e63ad4dc2c43636 2b1b06afc049ab64fb1272137db2e699 d336311e98e61eb4ab6924f4aad601f9 d04b685d2493a654287820a7bb190c47",
            "ltsmulti_fur a156aff52db5c20428ebfbe5d87c4ae9 a17f3dfc0dfa8d144926f1fd6499c1d5 1b4f6aa0cabb4e03bdc0af6e9ec3694d bef8bdc0b1154a9d87cce2da081dd93e 667e35bd0882e7046a86437796c7f026 d48ea0d95f91e934bbccb6b481d90dd2 1ba5633334d4f474eb551e600942d7a2",
            "ltsmulti_gem a6700e2b2daf09c4a8e881624b9d850c 8ce37802aebdd2646b4b297dc89f91e6 bb3ac6f67f10460bb897c1126f52b9c3 00e8df6d68ec46ca80a2e7491fc09248 - 9d449091a222b1a40b9296e0683a0cb5 1e1351a14111f7242ac60a99c9368437",
            "ltsmulti_o 5dc178b42714e4e4ea4e45f9713a3984 be154fdc23f922541ad9ee5e29c1736d cbe7e6c50eb046b28d984896fd7c563a faa61f212fc246d483dc0c2b502e8b8c 4865b92811b96e847a56c9d4951369e2 45b7daed9b429c845a3ba107bac4c1f9 fc1cb78c47ea23b4888469a488f1e0d7",
            "ltsmulti_ref 7cb61741bfc5dbc4fb9e68bedb3d823d 574ecf11818d40c498e2b301653f4ba2 8c933aca364040a497828bcf383e3092 98670773852342a0a9130751a984714c - 83df2674ded576e4f99dee3b24f08ee1 d94ec010df1ea324aa3149b534ad12d8",
        };

        static readonly string[] s_ntc =
        {
            "lts 2f43fedba59ec4b4482b001a14aeb1fc", "lts_cutout f28c0644ea753fe40966223a01c8df4c", "lts_cutout_o 3ca9d126bfd797b488a010df5b28682a", "lts_o c0b9b8b76fbb40440a0d495040ed702c",
            "lts_trans b57b6adeaaf2ec14f866931f98ccae85", "lts_trans_o df4a1c5a63cc42f4cbee0269a39884b9"
        };

        static Dictionary<string, (string container, string file)> s_byGuid;

        static Dictionary<string, (string container, string file)> ByGuid()
        {
            var all = new Dictionary<string, (string, string)>();
            foreach (string row in s_guids)
            {
                var words = row.Split(' ');
                for (int i = 0; i < s_columns.Length; i++) if (words[i + 1] != "-") all[words[i + 1]] = (s_columns[i], words[0]);
            }
            foreach (string row in s_ntc) all[row.Substring(row.IndexOf(' ') + 1)] = (Ntc, row.Substring(0, row.IndexOf(' ')));
            // lilMCR PCSS is made in the user's project, with GUIDs that come from the names of its files.
            using (var md5 = MD5.Create())
                foreach (string file in s_names.Keys)
                {
                    if (IsPassShader(file) || file.StartsWith("lts_aotess", StringComparison.Ordinal) || file == "lts_face_denoise") continue;
                    var hash = md5.ComputeHash(Encoding.UTF8.GetBytes("lilMCR_PCSS/Generated/" + file + ".lilcontainer"));
                    all[string.Concat(hash.Select(b => b.ToString("x2")))] = (McrPcss, file);
                }
            return all;
        }

        public static bool TryFind(string guid, out string container, out string file)
        {
            bool ok = (s_byGuid ??= ByGuid()).TryGetValue(guid ?? "", out var found);
            container = found.container; file = found.file;
            return ok;
        }
    }
}
