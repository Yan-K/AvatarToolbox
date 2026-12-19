using System.Collections.Generic;

namespace YanK.MaterialConverter
{
    /// <summary>Which Poiyomi shader has which GUID, 7.3 to 10.0, and the shaders of others that are made from it.</summary>
    internal static class PoiyomiGuids
    {
        internal sealed class Entry
        {
            public string version, name, guid, fullName;           // version "10.0", name "Poiyomi Toon Grab Pass"
            public string Id => version + " " + name.Replace("Poiyomi ", "").Replace("\u2022 ", "").Replace(" \u2022", "");
            public bool IsPro => name.Contains("Pro");
            public bool IsUrp => name.Contains("URP");
        }

        public const string FakeShadow = "5ab467a3a3d657b40836c4493ff3e51d";

        /// <summary>Newest version first; of each version the normal one first.</summary>
        static readonly (string version, string[] shaders)[] s_own =
        {
            ("10.0", new[]
            {
                "e9f30272e2d12c945851329f504df73d Poiyomi Toon",
                "9ea5d2df175e6f84785d5fffd69809a5 Poiyomi Toon + Lil Fur",
                "b357c1b1407f3ad4eba47df501cc613c Poiyomi Toon + Lil Fur Two Pass",
                "a19e06d869c537d4391955e43f631173 Poiyomi Toon Grab Pass",
                "fa7f9dc5d41366249bd0098f22c3c1cd Poiyomi Toon Outline Early",
                "997f84ffc30f9ca439a796739ced421c Poiyomi Toon Two Pass",
                "aaeaef15081a5154eac3e71b584c5472 Poiyomi Toon World",
                "63f1a49520e88be41888c86298e53c28 Poiyomi Toon URP",
                "3969baf45f800a749bdd84ca97341eca Poiyomi Toon URP + Lil Fur",
                "0cd02d134f25fa046b6de9236f3cd425 Poiyomi Toon URP Grab Pass",
                "0a22d5524572c6244a9bdb0f23bf5f66 Poiyomi Toon URP World",
                "a24c7f2b5aa9f75478a3abf1a4afc345 Poiyomi Pro",
                "2b0f5c7e9e6d7ef4ea95a82254d8d42d Poiyomi Pro + Lil Fur",
                "ef4d659770256ba40b893516cd4e7699 Poiyomi Pro + Lil Fur Two Pass",
                "028e3088845e88647bfb8100985f574e Poiyomi Pro Fur",
                "31f073458988e164292a056cd65c70c7 Poiyomi Pro Geom",
                "54f7d8e1a4ffc424490f1c9281afb67e Poiyomi Pro Geometric Dissolve",
                "c5ea2891b9bbd8d4cb408a5a07b2bbef Poiyomi Pro Grab Pass",
                "e32ba9b464d4bd147a514c82ec8977d9 Poiyomi Pro Outline Early",
                "57882b4d0899ad046bcaa235926e9b8c Poiyomi Pro Particle",
                "b6ee8d70e15754340800fff8dd1ac39c Poiyomi Pro Self Grab",
                "bd7f1ef2d9cc40a42bcd157c0e92f6e5 Poiyomi Pro ShatterWave",
                "073de4acf517eab43aa107bab29737d2 Poiyomi Pro Tessellated",
                "047b1f6427de17c4f916a93e160558c7 Poiyomi Pro Tessellated Geom",
                "9e3834be0ab83294a98a5da91c83d551 Poiyomi Pro Tessellated Geometric Dissolve",
                "b332e0a0d4785a542ab1a0e82867a0f5 Poiyomi Pro Triplanar Projection",
                "b5a2786a3d31e5745ab68d6a084f1a2d Poiyomi Pro Two Pass",
                "ccff42a00a09e9847a3e72868227aa53 Poiyomi Pro Two Pass Particle",
                "de86a09af9414654abf8157f356e290c Poiyomi Pro Wireframe",
                "b4ed1bbd171c63b43b8f92181c3abb29 Poiyomi Pro World",
                "cacc5c04e6c6a714eb080f1c1e9dbf21 Poiyomi Pro World Fur",
                "d5ac3d4f634d99843a03126b59d48d27 Poiyomi Pro URP",
                "922ed338d70464f4899de7a8ed233c7e Poiyomi Pro URP + Lil Fur",
                "806659fa3c0a7844ba231410b8f098bb Poiyomi Pro URP Fur",
                "8fa8fbd2c13e75441869df5fe42af9eb Poiyomi Pro URP Geom",
                "666d8c8e0f87f504bb17f838c515938d Poiyomi Pro URP Geometric Dissolve",
                "4568e92c51ea9634284c588e57919945 Poiyomi Pro URP Grab Pass",
                "240224a47ea159e4bba0113c6f29a8e0 Poiyomi Pro URP Particle",
                "5a8d7251024d1b14f8cbaa5cd7a52316 Poiyomi Pro URP ShatterWave",
                "75985a2ed1c538749a8d7e0a07aaf04f Poiyomi Pro URP Tessellated",
                "a63aea0c7cf09e44e8dc108da8d53a55 Poiyomi Pro URP Tessellated Geom",
                "12119e9fbbbf7e64c90d760d81681ba8 Poiyomi Pro URP Tessellated Geometric Dissolve",
                "0b34b9c276a2e05418dbeb953f9ed406 Poiyomi Pro URP Triplanar Projection",
                "14d6af4b964edf54eabec4660d443ddb Poiyomi Pro URP Wireframe",
                "0e3df917f51b2cf409751517fe0b4910 Poiyomi Pro URP World",
                "897e4f0318b821e489e2a7ff680b2114 Poiyomi Pro URP World Fur"
            }),
            ("9.3", new[]
            {
                "9444ce77bf4418748b1e8591b9d97f85 Poiyomi Toon",
                "e99d2df55dac44a4c921122fe7cf6ba7 Poiyomi Toon + Lil Fur",
                "47c3851517c96c84aae06d328a2581f6 Poiyomi Toon + Lil Fur Two Pass",
                "d141019541e4e44479fbd71ad42a2cf6 Poiyomi Toon Grab Pass",
                "21e56665a7e45184b9013fb9e4f7bc96 Poiyomi Toon Outline Early",
                "eda2412ac7ab2db45a47a521f6d7d8a6 Poiyomi Toon Two Pass",
                "a6839ad792f95aa41a941c7317aa1fe1 Poiyomi Toon World",
                "77f45810ea400c74e929db1f8ea09c47 Poiyomi Pro",
                "34127024aef6d024cbba0e4cc31212a0 Poiyomi Pro + Lil Fur",
                "817a582edd559e446b741985e9f5ff64 Poiyomi Pro + Lil Fur Two Pass",
                "60e25e22ba618fb4ea697234614dea32 Poiyomi Pro Fur",
                "00cf37d2dece34646b62514579918ef3 Poiyomi Pro Geom Wireframe",
                "c3a26bf5a5f93e942be1e4a78d753eaf Poiyomi Pro Geometric Dissolve",
                "05757319c71261a46a65943298a32f04 Poiyomi Pro Grab Pass",
                "6c2ebae0a71e33443a1f927d90a2703a Poiyomi Pro Outline Early",
                "92632e57ac725e249ae42b2fc967aa1c Poiyomi Pro Particle",
                "b4920b37bd3167d44850cedb9e5b1f92 Poiyomi Pro ShatterWave",
                "c840163bcf9217c47bd683bd71657ae6 Poiyomi Pro Tessellated",
                "3940adbf318512846854163393be5f08 Poiyomi Pro Tessellated Geom",
                "ee0b3cea5aa9f8b49b47793938c72fb7 Poiyomi Pro Tessellated Geometric Dissolve",
                "9f53ae95ffac3e84188db42145c07ecf Poiyomi Pro Two Pass",
                "db5a0f4b8e49a2146b206aa07f68bff6 Poiyomi Pro Two Pass Particle",
                "3b2d04b1ef05b2748a3554ef91b6de3b Poiyomi Pro Wireframe",
                "a11582d439d5e494986c4b421999c03a Poiyomi Pro World",
                "9a208f99f4d4b8044b28a1b8715ad139 Poiyomi Pro World Fur"
            }),
            ("9.2", new[]
            {
                "104003ab15a9f7a47b6ef0597225e771 Poiyomi Toon",
                "00a679886ff24e74585a2a9d37b3c8d7 Poiyomi Toon Grab Pass",
                "3210d19aa4851e148b6848177a017f02 Poiyomi Toon Outline Early",
                "73da03e2cd0afa940968d9c487e2474d Poiyomi Toon Two Pass",
                "1b58d372fe360874a8fb767d53f955b0 Poiyomi Toon World"
            }),
            ("9.1", new[]
            {
                "cef5dc16b30fdbb46b08ab424d41d1c0 Poiyomi Toon",
                "3eefd743f727e99419fa501e889c4998 Poiyomi Toon Grab Pass",
                "7845a1ca48a75804c8925b2bd5680f7f Poiyomi Toon Outline Early",
                "18de0e547c911de4e804ceaaa97a0b26 Poiyomi Toon Two Pass",
                "7bca35b6e5a09ee4cbdff5cc54a9bd49 Poiyomi Toon World"
            }),
            ("9.0", new[]
            {
                "23f6705aff8bf964c87bfb3dd66ab345 Poiyomi Toon",
                "bdbac715113578048ab7114aa3379a1d Poiyomi Toon Grab Pass",
                "aa7e588ee69e46f429e3daa4b3068311 Poiyomi Toon Outline Early",
                "fc2c2d7b9ec11d34785997ccbb86f496 Poiyomi Toon Two Pass",
                "68d4032c05798c44eafe02f272e6895c Poiyomi Toon World"
            }),
            ("8.1", new[]
            {
                "5ca92f1e9fc35504aba297fd1acd62df Poiyomi Toon",
                "c0aca4001823bf74e8a9538b3075bf56 Poiyomi Grab Pass",
                "d0091594032d90d46b8d5eaeaf065a17 Poiyomi Toon Early Z",
                "034460dc851505a42baca2ba6514f9f0 Poiyomi Toon Outline",
                "24edb77705ad65a49afb831f72747592 Poiyomi Toon Outline Early",
                "784867d15973a4847b1a6048d42c1565 Poiyomi World"
            }),
            ("8.0", new[]
            {
                "231d95ff7213dd74f82af136b256fb32 Poiyomi Toon",
                "9cdbe9241ea4aaa48944028272700834 Poiyomi Outline",
                "1513582543e8f6c44b1981e8689f7a52 Poiyomi Outline Early",
                "c933bce24d9d90747a5def016febd042 Poiyomi World"
            }),
            ("7.3", new[]
            {
                "917b37092bae034459c28c00a3a19b54 • Poiyomi Toon •"
            })
        };

        /// <summary>nHaruka's PCSS4Poi: Poiyomi 11 with soft shadows. It has nearly all properties of 10.0, under the same names.</summary>
        static readonly string[] s_pcss =
        {
            "a721f01ae61664f49b30cd8014a0f134 Toon",
            "6e67973ef9899cf4e89f2d5519157a57 Toon Outline Early",
            "70c290d3c671a9a47a47ac4b65c349e3 Toon Two Pass"
        };

        public static readonly IReadOnlyList<Entry> All = Make();

        static List<Entry> Make()
        {
            var all = new List<Entry>();
            foreach (var (version, shaders) in s_own)
                foreach (string line in shaders)
                {
                    string name = line.Substring(33);
                    all.Add(new Entry { version = version, name = name, guid = line.Substring(0, 32), fullName = (version == "10.0" ? ".poiyomi/" : ".poiyomi/Old Versions/" + version + "/") + name });
                }
            foreach (string line in s_pcss)
                all.Add(new Entry { version = "11.0", name = "PCSS4Poi " + line.Substring(33), guid = line.Substring(0, 32), fullName = "PCSS4VRC/PCSS4Poi/" + line.Substring(33) });
            return all;
        }
    }
}
