namespace QuickClip.ObsHost;

internal static unsafe partial class Program
{
    // Official OBS 32.2.2 portable archive, exact private runtime verified in P17-03E/G.
    private static readonly (string Name,string Sha256)[] TrialPins =
    [
        ("bin/64bit/avcodec-62.dll", "FC92FDFAB7B36D35ADBE2670238E03DA2FB640B4F84FB575BAA3E5440168C1FF"),
        ("bin/64bit/avformat-62.dll", "49735CE444AB91202F5E18FEA57B182C8CBF6D68E5B2474A3D866FD9CF5B6E51"),
        ("bin/64bit/avutil-60.dll", "91A0CCADFF6431B58EFD02CCA64B36BEF547D634D79566B9B019232D441B06EE"),
        ("bin/64bit/libcurl.dll", "B229ECB3E7BA91D65E2BF0BE28C3BB41BDB944B41EB38EA426777065E62D9225"),
        ("bin/64bit/libobs-d3d11.dll", "A2A065786F146EEE219031BC9A28845CFF78ABF570296E88DD5AD051ABB8188F"),
        ("bin/64bit/libobs-winrt.dll", "A77AE0EC5C2C23685D3C6DA15B6CB3339CE3EB7B528E52E969252B8C3F2639F1"),
        ("bin/64bit/librist.dll", "96463308FF07C31F1BD768CB842B05C4965191CBF080EEADD3B34738D1816059"),
        ("bin/64bit/libx264-164.dll", "87BF8A8331691B32CF6C8E9B282C9C2A825ED0B83EBA0F24E539F667C042684E"),
        ("bin/64bit/obs.dll", "9B9A76F64A1D27262209F1CFBEAF6D57A175CC4E823C71882BB7D5B5AB99BDCF"),
        ("bin/64bit/srt.dll", "4BC716719B6F142D60621D992B695E9D83AEACD8019C2C491AE8A7E6ACA00737"),
        ("bin/64bit/swresample-6.dll", "786BDB932EED3FEB588BA6957D277273A19367CC678E79C628EA7B31CADE49D9"),
        ("bin/64bit/swscale-9.dll", "E254F3CB131035214E152146016ABD08CCA3DC12C8D810E2809F27E363654C1C"),
        ("bin/64bit/w32-pthreads.dll", "C9A86555A0BC49A57E4FABB4D2AE384CE585BF744E41809DF851B5395727A674"),
        ("bin/64bit/zlib.dll", "2AD224C19800E03B741DE2BD1364DE9A2A7165B79BC03FB7125D66F7EDD3D0D5"),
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
        ("data/obs-plugins/win-capture/compatibility.json", "2D0B0D8005CAEF5E823FD9BAF9361DF473BA264B7BE38233E08C1312F9D39F12"),
        ("data/obs-plugins/win-capture/get-graphics-offsets32.exe", "4627F12B8295B1EBAFD9909DFD0EAA46583E68E8976C8FEF76E64122FD2149B6"),
        ("data/obs-plugins/win-capture/get-graphics-offsets32.pdb", "0A2338669B644E80A21E82D295D4CB8C2BAE1DBEC26C12E516D2FFBB277BCDCB"),
        ("data/obs-plugins/win-capture/get-graphics-offsets64.exe", "79ED6D2A983CC93A7AD6B96EB9D0FAE21871988A2823CCE11D4060ACE35753FB"),
        ("data/obs-plugins/win-capture/get-graphics-offsets64.pdb", "3B17F5A3D4F0EA7B40384B6C075640E4914320B6478A949EA57450A7EECA0376"),
        ("data/obs-plugins/win-capture/graphics-hook32.dll", "566B095DD1DE495A3F0233CB08D75AB3E7D7B184C80E2FC23F23F22CA8558632"),
        ("data/obs-plugins/win-capture/graphics-hook32.pdb", "5A5D2F4F209EE6972E1DC74B71820B0BADB2120CA4E960FFC2A5228047C3B682"),
        ("data/obs-plugins/win-capture/graphics-hook64.dll", "49C0DDEAC72B130D4F8AE90510219949022C1F992ADB48D81A4972F2CD6C2585"),
        ("data/obs-plugins/win-capture/graphics-hook64.pdb", "56F96A86A6E195F5E35C6D3CC8A8DD3CFE8B37A98B72B8F8A2FE17D9F8F65942"),
        ("data/obs-plugins/win-capture/inject-helper32.exe", "226DA6B414470D17A4B4D368BB55916AB3922B1AE10BB2325EA627F63B1AEA71"),
        ("data/obs-plugins/win-capture/inject-helper32.pdb", "37D3A17BCCFFB29924153CF1EEF3039865A0F656D2776C7ED4AFCBF7112ABDB0"),
        ("data/obs-plugins/win-capture/inject-helper64.exe", "A785AE14B5DEBAE83404942D5EF7A51C83A53C603D6F5A23162D7F52FF96D9FF"),
        ("data/obs-plugins/win-capture/inject-helper64.pdb", "E2FF4BE776E2B5AFCDB573E1EB7DA29E3EBDEBA033AD73EE65018DDE1B132D6B"),
        ("data/obs-plugins/win-capture/locale/af-ZA.ini", "6CC568ECBA39D22772241A73511458A3242E1269313007728B5DEA96460A3683"),
        ("data/obs-plugins/win-capture/locale/ar-SA.ini", "648CA065D8B6CD6E90DDEA8E8FB4D09EE8C53AC17165E77B7A17268DE212471F"),
        ("data/obs-plugins/win-capture/locale/az-AZ.ini", "DAE6722B82F4762171E57CBDBAA6F09C3BCFA03309DFA86721C59E4518EF9089"),
        ("data/obs-plugins/win-capture/locale/ba-RU.ini", "7A2D99CD5E8EBE14B44B5686D082FB4367508E120F7594812A7ABAA1C85CA031"),
        ("data/obs-plugins/win-capture/locale/be-BY.ini", "E86F60891BF96ADA7EA70483923CE98CBDC4BEDBD0DD61DAB5D17C9EECA2C2B9"),
        ("data/obs-plugins/win-capture/locale/bg-BG.ini", "131E9EAF0DFECF52CA3BD69D255B93DCF2BCD83765831859AC5F95EF42403436"),
        ("data/obs-plugins/win-capture/locale/bn-BD.ini", "642C3665BE04C5D8F39C129D8097CC090C480FA5C2B5F79340BC49D3DA60EB9C"),
        ("data/obs-plugins/win-capture/locale/ca-ES.ini", "56CA607F3B1405AA5485BE1E58AA97FB9EB2054D721DEA7D67B6E9C3C4C0A530"),
        ("data/obs-plugins/win-capture/locale/cs-CZ.ini", "3784678CC0B41320ABA07190F814FC8176FB4ED27F77127734C98691C4FC7066"),
        ("data/obs-plugins/win-capture/locale/da-DK.ini", "8F3EEF5174B70274E0327A0B59AB6B5EE4D00C789EDDEBB9EFD428AF41BF8F08"),
        ("data/obs-plugins/win-capture/locale/de-DE.ini", "34CA67E0564FD6FA71B074C351ADC26900D209255C70CC9753565FE05B46D54B"),
        ("data/obs-plugins/win-capture/locale/el-GR.ini", "BA38C4E9084887116CEB53782B1F27FAAC2C8AFF63348F4C629B2EE4A1D5E634"),
        ("data/obs-plugins/win-capture/locale/en-GB.ini", "80789BC1D55EF83E17D52D661CC5C9BBF6336105EDE44229D1354E0698A347AB"),
        ("data/obs-plugins/win-capture/locale/en-US.ini", "A4ADF55F3115083E9EADE4C9C41E95E31F3512C1EE6BE050CF955770E35B38F6"),
        ("data/obs-plugins/win-capture/locale/es-ES.ini", "CE279C7FB909069E7B0138E530272FE35711704E00A824B80231D083E5E57D3D"),
        ("data/obs-plugins/win-capture/locale/et-EE.ini", "4CC97901A65B79878C1C90561B97377FEC9038A076D7068A995D7CBB01451932"),
        ("data/obs-plugins/win-capture/locale/eu-ES.ini", "E05B1F278BB44479094EDE2FCAC9A73A2EFD4CF41F9FBA8FD1A50A29B3FDD6EC"),
        ("data/obs-plugins/win-capture/locale/fa-IR.ini", "BEFFD3D3A51BFE7E1FAB946C2D25186D933D9032246719AC7F7315E02C18E166"),
        ("data/obs-plugins/win-capture/locale/fi-FI.ini", "77117444310C2183923DC6C16D96FC5311D3FFF42EB769D8C70E7C1DC80D6B77"),
        ("data/obs-plugins/win-capture/locale/fil-PH.ini", "023A2A09F6F29A756E6E2DF432293675324634F21DAE28CE625BC52DFB666E4B"),
        ("data/obs-plugins/win-capture/locale/fr-FR.ini", "C39CDB1006277977E49B9668876ED971EE92EC11A2B315EC64E2BB7F972CDE84"),
        ("data/obs-plugins/win-capture/locale/gd-GB.ini", "8DC00F707A15D08460D6AA81ED8E4FBAF3060B6DCF3CD92A4073B41CA96B2DD0"),
        ("data/obs-plugins/win-capture/locale/gl-ES.ini", "781D4A54EFFF67B08E9A3166799F7ECADE75E4FA774846C77A101714C644EADB"),
        ("data/obs-plugins/win-capture/locale/he-IL.ini", "4931ED59A5577FC2A02CE1F1775CE1F5CEF883A40E3F4A4E1BDA22A062D311AA"),
        ("data/obs-plugins/win-capture/locale/hi-IN.ini", "850A875B86351846F77FD238313444002EFD33F4F6EDC3E9A047390ECC6C608B"),
        ("data/obs-plugins/win-capture/locale/hr-HR.ini", "5EE02587DE98C878B600043C5110D2890F6C8D8416E7A151CFBD33CA07D5459A"),
        ("data/obs-plugins/win-capture/locale/hu-HU.ini", "2132363894355E08A2C4496CA65FC361D6F785500A93BE68C39AB0E491C3037D"),
        ("data/obs-plugins/win-capture/locale/hy-AM.ini", "16782AA71B6000CA26E8F852DD4CD6C9D8B3AFA1BBDDCE57EAF6B06CBFB88C06"),
        ("data/obs-plugins/win-capture/locale/id-ID.ini", "5BB963743A25D00BCDC798CBFDED9A25A410FA0506F1431661AE0E6C04F279B1"),
        ("data/obs-plugins/win-capture/locale/is-IS.ini", "7E1983E0FD68795603BD3B3B57CFFC867453ABB22337C699A54E7DB875AEA74A"),
        ("data/obs-plugins/win-capture/locale/it-IT.ini", "475A729FBC7BC1E648D14BC16096E4C9D8CB7FE92560C84E27FD1C6D2D8F6E08"),
        ("data/obs-plugins/win-capture/locale/ja-JP.ini", "F206F8C123EFFC747C3358E70437CCA7F3BE4A2B7E7982185453A0227E37B9B4"),
        ("data/obs-plugins/win-capture/locale/ka-GE.ini", "D0527B1A9D6B8AF1A34AEF243D244B29097B19BB4A366D4ABED2C86628FF02E7"),
        ("data/obs-plugins/win-capture/locale/kaa.ini", "FBC4E67FEE68821006BA40794AC7B55D4D15FEB9D15A8F72531954FCC0E65892"),
        ("data/obs-plugins/win-capture/locale/kab-KAB.ini", "810DC8369562B3534D93EAED1583589F17D5196BE9422F0DEDD90AAE6FCE0C36"),
        ("data/obs-plugins/win-capture/locale/kmr-TR.ini", "A8D4112B0DF55A4634E89D3A021C3E8BEE5CC8EC00B79D9E6CC188ABC9C3F5B3"),
        ("data/obs-plugins/win-capture/locale/ko-KR.ini", "714DF59AFE9D5EC3B6D44166B72D10000EEC62A8773DAD7A48BB8D2D8B58A14B"),
        ("data/obs-plugins/win-capture/locale/lo-LA.ini", "C2B82703EB8FD172A8B298CCE8FCC79B42F9ECD5B1BE326CEF911872FBE9D966"),
        ("data/obs-plugins/win-capture/locale/lt-LT.ini", "C4513E8FAAB32085B1F54755167E25517B5924D4952C40BF6F53905755F69D91"),
        ("data/obs-plugins/win-capture/locale/mn-MN.ini", "301EE8F67D4E80E3E8A8567A0D20BC91228F2ABBBF712B8D15AD1EE9B75C8EA2"),
        ("data/obs-plugins/win-capture/locale/ms-MY.ini", "F1A30CF3A2DEC562A93CBC5D59E55E72FE478FC49189C242D33D248A698C6B7E"),
        ("data/obs-plugins/win-capture/locale/nb-NO.ini", "0A43AC432071B3111D13902A8652E43AADE37E0438011EDE1809B4821C09B6D2"),
        ("data/obs-plugins/win-capture/locale/nl-NL.ini", "4AF73DB4D4536F0813B7F0B5A1F23E8F12452D6528A779DFA98D2C2F64138168"),
        ("data/obs-plugins/win-capture/locale/nn-NO.ini", "458DD069B8F4E165EA992525BAE0EBF2051EC45458D7F3D45B255E7B6B8361E0"),
        ("data/obs-plugins/win-capture/locale/pl-PL.ini", "7C6B56997C997E4A5D2E865219878A9BE445436D6A048C6817A7FD4C7903D6D7"),
        ("data/obs-plugins/win-capture/locale/pt-BR.ini", "129128FBE9EDEF57AD3AF010A9D3640DD163BE28C64CDA6498B85B94393406CC"),
        ("data/obs-plugins/win-capture/locale/pt-PT.ini", "9C62F24D0A8D6D6D0F38130A18423B6C2235861C1A2C4952979EF0F57506C5AC"),
        ("data/obs-plugins/win-capture/locale/ro-RO.ini", "E8C761CA317850441C2D943B7C399DFC7AA02614A2363EA98961201B7B77E22E"),
        ("data/obs-plugins/win-capture/locale/ru-RU.ini", "DA717A128616A72F395B51836030FE2BBBB80E9CAA82BFCADA3B391857AB0F4E"),
        ("data/obs-plugins/win-capture/locale/si-LK.ini", "0102101CEBDDC24D468EBECCD96E922983079998DE129C36CD53BA799A375FF0"),
        ("data/obs-plugins/win-capture/locale/sk-SK.ini", "462DEF8C27ACC11C105CFA79B30621B538C0B00E1EE6FB0D112F3343099F0711"),
        ("data/obs-plugins/win-capture/locale/sl-SI.ini", "0BEBD9D9F7122B89D0E5EDDF4B57BF08010E1E4A8A6E6941A057C45B405CDCB7"),
        ("data/obs-plugins/win-capture/locale/sq-AL.ini", "726A560975C020873EC3B85763406FB91E00FBC2E95377BCEAFDE8EE472B8B37"),
        ("data/obs-plugins/win-capture/locale/sr-CS.ini", "955E837D4958B4F6E7CC182617909B82CCD7E308BE96A0CEBB4BAAB7AEEFCD69"),
        ("data/obs-plugins/win-capture/locale/sr-SP.ini", "65A4C361FC4A31B2D694AD61226E742A072BAAF74D2D7914AD5FA50D7B9A2288"),
        ("data/obs-plugins/win-capture/locale/sv-SE.ini", "29E6A9E99089B8B82189781AB3AB85695C86452E99FC11EDCB31F280B7B8BA95"),
        ("data/obs-plugins/win-capture/locale/ta-IN.ini", "DC7FC7D8B0CA585811AA1FA4FC4B3ADE4DD68B46269225EC04E89FD128AFE4A5"),
        ("data/obs-plugins/win-capture/locale/th-TH.ini", "6313FA65F3B7FEA1C7B37A4EB8FF44C9738DCE6348C1034CA1C949043B2D2FE9"),
        ("data/obs-plugins/win-capture/locale/tl-PH.ini", "2D0E1185B99BD6BF342901E7BE0620A8157D06C626DECE760EFF0A1F40D8CDB7"),
        ("data/obs-plugins/win-capture/locale/tr-TR.ini", "EC00C4CC3E6A90FF15C993EEFF21ACF90266DEDAC01FAD982B0557B48B41965A"),
        ("data/obs-plugins/win-capture/locale/tt-RU.ini", "B51C9908D733CAF6D6B2AE2585E2DF5E86C459E4253AD00C7FC06437FA9E0C58"),
        ("data/obs-plugins/win-capture/locale/ug-CN.ini", "61D788C8DCC1CB08F0F14E73C581F868BB3E89C89CD161D5A687F6E0841EC17B"),
        ("data/obs-plugins/win-capture/locale/uk-UA.ini", "4B88D03613E06CE630EFD4B9D706C21F5320E51DA5A042FDDFC444FFCC2D1942"),
        ("data/obs-plugins/win-capture/locale/vi-VN.ini", "73A08F0F8D9C2873C74D54C432707B592D36D050906653AA3D45669498FE31B1"),
        ("data/obs-plugins/win-capture/locale/zh-CN.ini", "45C72767A532FF8D9FE4E8472FD1AD4E9F5935C93620D263DF3B88F783BAB6CB"),
        ("data/obs-plugins/win-capture/locale/zh-TW.ini", "F7B80FD345BBB8D80BF58FB6A13A53498230752B9F9B16CAD774D2E47BC4BC8A"),
        ("data/obs-plugins/win-capture/obs-vulkan32.json", "C16E0707AE66AD71E8A0720AEB6E6997A1017F19762333452AEF692115A9AB41"),
        ("data/obs-plugins/win-capture/obs-vulkan64.json", "7B6B0813FB58B276847A8583EB5C3F94AEE7D7AD0AE3A1EF6133D5D8771F20F4"),
        ("data/obs-plugins/win-capture/package.json", "06E8EC3C8D75F07DE3D783AE3A585DAF7251AEA1C94506CD99BC4F3D389A1788"),
        ("data/obs-plugins/win-capture/schema/compatibility-schema-v1.json", "96AD2925C75BE1D114D0DEDCFACC005A936DEDF1AD8B5E91946D21B58C018DF4"),
        ("data/obs-plugins/win-capture/schema/package-schema.json", "524437ADDBDA00D3A64413B639847211054905A959786A4A5609FCBBB1F101F5"),
        ("obs-plugins/64bit/win-capture.dll", "D251F79DAA9179F50A43C10FECB277ACAC3AEE7489A961BFDBB9C629E1A4DEE0"),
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
