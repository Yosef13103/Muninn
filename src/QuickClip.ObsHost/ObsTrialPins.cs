namespace QuickClip.ObsHost;

internal static unsafe partial class Program
{
    // Official OBS 33.0.3 portable archive, candidate pinned from verified official archive.
    private static readonly (string Name,string Sha256)[] TrialPins =
    [
        ("bin/64bit/avcodec-62.dll", "F33398FCCFC88C3CE6C1432282C696CE3DC53DD37AB67D94664E36D90881A959"),
        ("bin/64bit/avformat-62.dll", "7F4880D095C17676E31BEBBC741C66291799C011E2E417B98078E05359E792EE"),
        ("bin/64bit/avutil-60.dll", "5FE631BD6B7D1031B58C10CDA3453EFAC2C19BF2D504D7296011AF9B3161897B"),
        ("bin/64bit/libcurl.dll", "60D290D15C071E06E34525905EBD83A85F666C8DFAB5DCBB78D54CA06A611FE2"),
        ("bin/64bit/libobs-d3d11.dll", "7A7BC8E5B34FA025C39FB371C3F14B2A10EA40D146BB40D220AFECE685421AFF"),
        ("bin/64bit/libobs-winrt.dll", "11D66A6D7C45069C8F0A148FB9EFF0DDFEF3E766F82496CCB62AA83DF22AB63D"),
        ("bin/64bit/librist.dll", "577B49C650D6D81242C444AC0BA39073D23AA74EB3BEA9BE18DB3D37E6856F8B"),
        ("bin/64bit/libx264-164.dll", "2ECE01D406A7349A73B14F14F8107893A4BF146856C7A715DD365B6360970D45"),
        ("bin/64bit/obs.dll", "4AA1EFD403D8C61A54C2E72D04C9B94DAD9D53F0D96CD5D6E61B2FC218B67F0F"),
        ("bin/64bit/srt.dll", "A5687046579D3246145E4A13248B7C98FC1D407E7ACD2ABB20FD40998BEB6097"),
        ("bin/64bit/swresample-6.dll", "8C08FEB5FBA01D9F2EE3A105DF5ED771811C72629AD68A6CFF0301ED3AA186AA"),
        ("bin/64bit/swscale-9.dll", "80A4E580B67FD2C4367458691049DEA21B684BB45BB7475D9D7F6A0FBF79447E"),
        ("bin/64bit/w32-pthreads.dll", "02D181FDE6BEDAF9E740F10CD6D89EE9E5758844E7F3AF19E6C203112E92A3F2"),
        ("bin/64bit/zlib.dll", "394B5996DC19E78FD10FA1B47D131C5791FAD3E455DA2CDE8A2A3360A17AE71C"),
        ("data/libobs/area.effect", "3BF632F2AB2056CCAF74C1F56A34CADD5B29812CDB7CF967BF3E53757540CAA8"),
        ("data/libobs/bicubic_scale.effect", "A962B315CD03C3149DEDBFD128F5563CB6DF669DDE198A7632DE76C86E93C055"),
        ("data/libobs/bilinear_lowres_scale.effect", "EEBFD026DE29E8ECF62D90AE9646ECDD55FF2731CBCC366B47B5353C85965FA0"),
        ("data/libobs/color.effect", "5FE89AF99F707429BAE0985B65B93473547513EDC5F83C43738CA09CE3D0EEBE"),
        ("data/libobs/default.effect", "707EF4C3B382BF55A250BCDF5B3A3A6E02979BD6E39B7F6DB9DD85FD06CB0CAF"),
        ("data/libobs/default_rect.effect", "45325B60C89C13FAEFD0533F34EEA048AD7EFB07C68EC5104F6B1F2EA44B615B"),
        ("data/libobs/deinterlace_base.effect", "9C1735216BC3268791F711F821C935A8DE3FDEA0559D4031658050F6EE38221F"),
        ("data/libobs/deinterlace_blend.effect", "7CDD736089D0034B62FACFE17EC71DF6C347AEDD729E75C80F3842D50FACAB9C"),
        ("data/libobs/deinterlace_blend_2x.effect", "A3D8C06245411E3E7A9F1BF0E185848DE8A542A16E42B7EECBF6CCDC4986445A"),
        ("data/libobs/deinterlace_discard.effect", "E3F8E4F257CB18815F4E25493D3E385C2A7CB3D940556DD9C5D662561F7D08E9"),
        ("data/libobs/deinterlace_discard_2x.effect", "A67FA144B413473506C05EA923ADF62216D0CA9BCF2457861ED6987A58DE8283"),
        ("data/libobs/deinterlace_linear.effect", "555E40CB29F9DC7CAB478D55A1717468835DFDEA7236D297F829C50AD366BD8D"),
        ("data/libobs/deinterlace_linear_2x.effect", "3F8565706207A1BB0CA672444DC47525C6B7ADC55C5A90A0BCB4044322D56A10"),
        ("data/libobs/deinterlace_yadif.effect", "E627A3007DA2A896EFDC38D6FA7BE98A49446CC6B109D6AE0BB0F8F8A55E280D"),
        ("data/libobs/deinterlace_yadif_2x.effect", "AB376F38A814ED99C92133AABF430D9D7B52675BC5439813007A7C2AEAC960AC"),
        ("data/libobs/format_conversion.effect", "A11DD9A6D6924BFFE8EAAF52B31354F5714418332A046C8A1A922BC6BA5D5A07"),
        ("data/libobs/lanczos_scale.effect", "1219F404147DE1E0D97E489F7E05477B9CE08E0705B53DBBC3DEF036FACE9EC9"),
        ("data/libobs/opaque.effect", "CA56AFB3EF6D174DF1D5C7286EB5CEB98063D792B377285B6BE0D9421C312BF8"),
        ("data/libobs/premultiplied_alpha.effect", "3E299B84421F31B1E088E1BDC2325A69917A85BF3EB3D8D0D8EC7FAE93EC5600"),
        ("data/libobs/repeat.effect", "CF0A3D164891BC27DD525C3D1530721697892CADD8773D7067DFCC40B1F53194"),
        ("data/libobs/solid.effect", "8785767DDD87A2BE6F7F29FB7C3C2FD71816B0CD120CE2535CEB0C3E575A49AB"),
        ("core/win-capture/data/compatibility.json", "67EA59EE82B8F8BBCEEB5B06EAF247DC8E36BB74123407B53AA44A10247C34C6"),
        ("core/win-capture/data/get-graphics-offsets32.exe", "D761A8ABFC2AFB8392D561766A06A7D44D072558C49996DC78952CA221B6AD13"),
        ("core/win-capture/data/get-graphics-offsets64.exe", "46AA1BD9B246D5165A27B597B791B3B6D5E8BF6A1B4008F510BC9995CCCEBDAC"),
        ("core/win-capture/data/graphics-hook32.dll", "E51B81645DF3B06458547D9433EAA6B679B1E8FEB214EC14ECDFEB23E2A34B66"),
        ("core/win-capture/data/graphics-hook64.dll", "1261CF476829354A3831E97BC77B9AF6A1340832E3ED4E079DC2B98B79857D2A"),
        ("core/win-capture/data/inject-helper32.exe", "2BCD432D538EF4A9999FF9BE5BE1CD9079DFF94EB60C7E1AD0886BF6A822D122"),
        ("core/win-capture/data/inject-helper64.exe", "4ECC338F9232817F19A3F0228BD3DE4FB8BDDABFFA65A94B9227C02A1545BB0D"),
        ("core/win-capture/data/locale/af-ZA.ini", "3AE4AF8C8EC6B9AEFBC554DA40CAA625C49BF731EFCDA05907C9BCF0BA14B483"),
        ("core/win-capture/data/locale/ar-SA.ini", "CAE81BBDAD0ED914E06A6ACBD5348F945BE5AA692AA862B066AC9805ABB27C20"),
        ("core/win-capture/data/locale/az-AZ.ini", "1EFBC61451812CF3D5010AE3236C8C08E7A4E7B37F329235C07FA3E306328C9E"),
        ("core/win-capture/data/locale/ba-RU.ini", "7A2D99CD5E8EBE14B44B5686D082FB4367508E120F7594812A7ABAA1C85CA031"),
        ("core/win-capture/data/locale/be-BY.ini", "0A637FA1BEBDA1E5C7BF2D7CF8B442407A7B6C2CFF050D3118D4DAE0449F9E26"),
        ("core/win-capture/data/locale/bg-BG.ini", "9614E3C0CA7B2D8A0AADA259613346CF6C6770664BF19E6196B14F1FE7D32FA5"),
        ("core/win-capture/data/locale/bn-BD.ini", "3F5276BCA2E60A1000C5E2D1DC071DA04806FDA268A1C74F3225E7D54C6324AC"),
        ("core/win-capture/data/locale/ca-ES.ini", "128360B75AD0402101E94AA0538B09B7CFCB635700583D027D44E43407B67571"),
        ("core/win-capture/data/locale/cs-CZ.ini", "7EFDBAA13855486C72DCC68203CCC86E09C02D021D56C0F5B789CE8BB7770E68"),
        ("core/win-capture/data/locale/da-DK.ini", "DCE4023E9DEA54F6F1DCC5D7510B6215027B6DADC549345DDD98109D3749EE77"),
        ("core/win-capture/data/locale/de-DE.ini", "AA6983D2C560A304F203F3EDB8CF1A12BD695B3407F01AED623B8D33C8A9945E"),
        ("core/win-capture/data/locale/el-GR.ini", "652E5796BF22E022F6257D04CA4C0D1D1F8DCEE7BE48A1F16E94FCEC00F7DFC9"),
        ("core/win-capture/data/locale/en-GB.ini", "80789BC1D55EF83E17D52D661CC5C9BBF6336105EDE44229D1354E0698A347AB"),
        ("core/win-capture/data/locale/en-US.ini", "1926AA49F72B7C99BD69C0FF67A8F15A20384156591554357E2D58B7F645F368"),
        ("core/win-capture/data/locale/es-ES.ini", "DB72CFBA51BC8863A47373D4A43A7D04780B1E18AE29838653A09B542B7A7518"),
        ("core/win-capture/data/locale/et-EE.ini", "498110A80955609AE9082D497B1441C247343F8F2EF9C13476912DCAB220F060"),
        ("core/win-capture/data/locale/eu-ES.ini", "4CFF09ACB350F885ABD0597F33A44717265CA9FA53FE28AF616665FB671F6EA8"),
        ("core/win-capture/data/locale/fa-IR.ini", "3963D10825ADED9134550C459AABE3197DA2EADCAA04F9B54E252ADA0FFD14B7"),
        ("core/win-capture/data/locale/fi-FI.ini", "87C5BC472D1FEF880B52DE59851B726E0EC31D097D304FF740218A17C375ECB4"),
        ("core/win-capture/data/locale/fil-PH.ini", "22C8D7A89767D2B69F12A7168E653688E9907390B20172D1E108AC1A53B2AB0F"),
        ("core/win-capture/data/locale/fr-FR.ini", "69F4FB0CDB4BEE0B7B2577936D403C182C264BED440FFC8012A6E8417D3587CE"),
        ("core/win-capture/data/locale/gd-GB.ini", "557B00A1F26B5BA40E60B8689EC3EEBD5DE8EB87F864D2B1AA5CD2BDF1A197F0"),
        ("core/win-capture/data/locale/gl-ES.ini", "57E4C12E013AD23BB4648C14033EA2F1D8C88EABA21837210B27CAEA1AA22A36"),
        ("core/win-capture/data/locale/he-IL.ini", "32A3B50FAE4329C3104BC04ED2AB1D36D6FF8B3C2DF4524286F53D3816BAEC05"),
        ("core/win-capture/data/locale/hi-IN.ini", "089AC3E1F024DF7DB23C2DF36C9521DF007A5E223E3123214140F23D59F21B67"),
        ("core/win-capture/data/locale/hr-HR.ini", "A30F757DA2780C9984DD002A6E5C8FC8F33DD40F94A68814AAB839F0D64D25D9"),
        ("core/win-capture/data/locale/hu-HU.ini", "13B99E1E65F571A8D7E9F5678C8F82A60E7EC91874FC651A21B525AD9C2EC6FD"),
        ("core/win-capture/data/locale/hy-AM.ini", "F7EB03271099009B126EA7D0D4D7414D846C6A28144BE407D1B64EE528B207B9"),
        ("core/win-capture/data/locale/id-ID.ini", "4AB841B965F0D15555BFBBBE165D2BAAF3902B71C064C5DD7340C43963AD3517"),
        ("core/win-capture/data/locale/is-IS.ini", "7E1983E0FD68795603BD3B3B57CFFC867453ABB22337C699A54E7DB875AEA74A"),
        ("core/win-capture/data/locale/it-IT.ini", "297B9AF70DF2A454D08B8F3F07AC767B01ECCB8464B61C8CD5296A5E0B512F73"),
        ("core/win-capture/data/locale/ja-JP.ini", "4C479DA641727438F66DDDE2FD644F18A37F09EA3DFD2CFE7847BF12DF5D3CFC"),
        ("core/win-capture/data/locale/ka-GE.ini", "DA3243D2C9777E2833C43EBA567C18CB427276C3C92D2493EE10C33619CC386E"),
        ("core/win-capture/data/locale/kaa.ini", "A3B80307255322A5E50ABD38C430ACAD13BA9E307DAACFC68AC1DB5EA37567D9"),
        ("core/win-capture/data/locale/kab-KAB.ini", "707531146A69B6F478143986F70773E0E38F384432B40EAE0A493A6082220293"),
        ("core/win-capture/data/locale/kmr-TR.ini", "43C9186249593412B00005A5548EBC845242CEF52F540136A6661DA9F8B664EB"),
        ("core/win-capture/data/locale/ko-KR.ini", "FCF5EDB77085EC5E9B5BBF4D2017DC14412314097C1352D22D7FBFE54D551317"),
        ("core/win-capture/data/locale/lo-LA.ini", "FF2343CAF25D7193A16435A44B8597B36950807450FD872A7773F33DC6534790"),
        ("core/win-capture/data/locale/lt-LT.ini", "3DE9E0A7F492ED97952ED7938C6B5366AE830F0E96D07439959377D8D0A9EE81"),
        ("core/win-capture/data/locale/mn-MN.ini", "301EE8F67D4E80E3E8A8567A0D20BC91228F2ABBBF712B8D15AD1EE9B75C8EA2"),
        ("core/win-capture/data/locale/ms-MY.ini", "8A67985E7EEE1B252E8EE0C173CA8B1A0C18FF0C7A5354522B39371C7A0B04CC"),
        ("core/win-capture/data/locale/nb-NO.ini", "46F08678A0E3E7C2154BD9649AD21ACE73E5A96B9AFF8468AAFE3879E9A4EE77"),
        ("core/win-capture/data/locale/nl-NL.ini", "EB8AAF0279836F758068B6CC62D967648943E76B66970C983F46E0100D494A87"),
        ("core/win-capture/data/locale/nn-NO.ini", "458DD069B8F4E165EA992525BAE0EBF2051EC45458D7F3D45B255E7B6B8361E0"),
        ("core/win-capture/data/locale/pl-PL.ini", "8122D40AB9843F0CCD3E085E9313AE5CA91EB50362734244E346E844163A8194"),
        ("core/win-capture/data/locale/pt-BR.ini", "F054062B701DABBAD5CAD760299B8C926AEF3984ECC54936F22FDA6F1EDE761A"),
        ("core/win-capture/data/locale/pt-PT.ini", "FBB5D5AE6444637FBFC008C1F881EF1B68793DA4C61D8EC23DCDD2EDFDD46931"),
        ("core/win-capture/data/locale/ro-RO.ini", "CC949851CBAA7F0957DBD76E8C86E580D1EBCC8967848A6690C5B29D17168F69"),
        ("core/win-capture/data/locale/ru-RU.ini", "9C8B7BEC27A8296567179B453C75D2761590AD1D455F33D8C6ED09EA225BC0A8"),
        ("core/win-capture/data/locale/si-LK.ini", "EE12370A5F3DD59C87DB489F083E10D455F2113587E0AB901E4054384D4E83A9"),
        ("core/win-capture/data/locale/sk-SK.ini", "EDFF591AC78B71DBE1108F4A0A29E8AFEC3FFB26A7EC2E924425671132C18B9B"),
        ("core/win-capture/data/locale/sl-SI.ini", "A99F8D8393177283864855924503DF08DD929E26D1E07F20F31F82B8BBF64F1D"),
        ("core/win-capture/data/locale/sq-AL.ini", "9C05E4BC65F75C00A310F1005DF4A2C6DA343FE416B702045FF38757953D7130"),
        ("core/win-capture/data/locale/sr-CS.ini", "955E837D4958B4F6E7CC182617909B82CCD7E308BE96A0CEBB4BAAB7AEEFCD69"),
        ("core/win-capture/data/locale/sr-SP.ini", "C8111BB88FCD2F8B9D42CF3D5DB8FD8BE81084259EAD1C106C6FCF248CD35EA1"),
        ("core/win-capture/data/locale/sv-SE.ini", "778EA975B32C4C826CEB9F3C9BF21F1E8EEDD33507569D84C0918BBBD99156B9"),
        ("core/win-capture/data/locale/ta-IN.ini", "1CC11417F73E721EA0713E153C919944D677B1B380CC1752B02BDBF3E9191482"),
        ("core/win-capture/data/locale/th-TH.ini", "8F92A7307585D87533E73CB6AE4B443327C6E872D971F55681DAAD1591205BC5"),
        ("core/win-capture/data/locale/tl-PH.ini", "2D0E1185B99BD6BF342901E7BE0620A8157D06C626DECE760EFF0A1F40D8CDB7"),
        ("core/win-capture/data/locale/tr-TR.ini", "9CB7D580941EE60FD92E93ACADBEC9C0CE9A1A875C2AB4668E598FFFD5E5EC51"),
        ("core/win-capture/data/locale/tt-RU.ini", "BD89984A70595A3924AED62C8E3B8A0F76C42C82CBA848E78B009833710D539D"),
        ("core/win-capture/data/locale/ug-CN.ini", "0FF901F17502CCE05A4F81B8B6CF6CBF6D9C3C1934C948C69C384A0029A26465"),
        ("core/win-capture/data/locale/uk-UA.ini", "EB4C2E5CBEF37E6F568CECD60B373A4B5743F4ED2A0DEF3FEE24D3DEE6B51CC2"),
        ("core/win-capture/data/locale/vi-VN.ini", "5E8D96F6E7B778EB49C16F3CDBF8A30F7EA84489232431ED80C1192765757517"),
        ("core/win-capture/data/locale/zh-CN.ini", "FB050A70C858C57DFD399CF9E11E1045ED3A534B051777379EDA06060F6C3DB1"),
        ("core/win-capture/data/locale/zh-TW.ini", "A80EFBCB8AA1D274123CF714726DCF1A8EC0B147AE8EBF760D8BE087070EBAE1"),
        ("core/win-capture/data/obs-vulkan32.json", "C16E0707AE66AD71E8A0720AEB6E6997A1017F19762333452AEF692115A9AB41"),
        ("core/win-capture/data/obs-vulkan64.json", "7B6B0813FB58B276847A8583EB5C3F94AEE7D7AD0AE3A1EF6133D5D8771F20F4"),
        ("core/win-capture/data/package.json", "AEA3DAAAAFD45271EC4AC12BA20E7416ED6120B47807662CF6AF32FA67F37D78"),
        ("core/win-capture/data/schema/compatibility-schema-v1.json", "96AD2925C75BE1D114D0DEDCFACC005A936DEDF1AD8B5E91946D21B58C018DF4"),
        ("core/win-capture/data/schema/package-schema.json", "524437ADDBDA00D3A64413B639847211054905A959786A4A5609FCBBB1F101F5"),
        ("core/win-capture/win-capture.dll", "CE219A2E991E4273563F20E3E3061F84C9692D65689FD71E4B8DF1A5D5C2A49D"),
    ];

    private static string? VerifyTrialPayload(string runtime,List<FileStream> locks)
    {
        try
        {
            if ((File.GetAttributes(runtime) & FileAttributes.ReparsePoint) != 0) return "failed trial-reparse";
            var expected=TrialPins.Select(p=>p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Enumerate without following reparse points; reject any unexpected path.
            var dirs=new Stack<string>();
            dirs.Push(runtime);
            var actual=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while(dirs.Count>0)
            {
                foreach(var path in Directory.EnumerateFileSystemEntries(dirs.Pop()))
                {
                    var attr=File.GetAttributes(path);
                    if((attr&FileAttributes.ReparsePoint)!=0)return "failed trial-reparse";
                    if((attr&FileAttributes.Directory)!=0)dirs.Push(path);
                    else if(!actual.Add(Path.GetRelativePath(runtime,path).Replace('\\','/')))return "failed trial-duplicate";
                }
            }
            if(!actual.SetEquals(expected))return "failed trial-payload-set";
            return VerifyPins(runtime,"trial/",TrialPins,locks);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return "failed trial-payload";}
    }
}
