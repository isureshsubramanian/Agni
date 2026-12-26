using System.Text.Json;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Diagnostics;

internal static class SamplesKit
{
    public static readonly string[] NotProducibleYet = ["AGNI0001", "AGNI2207", "AGNI3045", "AGNI3187", "AGNI3623", "AGNI3672", "AGNI3673", "AGNI3674", "AGNI3675", "AGNI3677", "AGNI3680", "AGNI3681", "AGNI3741", "AGNI3742", "AGNI3743", "AGNI3744", "AGNI3772"];

    public static readonly IReadOnlyDictionary<string, (int? Line, int? Column, string? Text)> DocumentedPositions = new Dictionary<string, (int? Line, int? Column, string? Text)>(StringComparer.Ordinal)
    {
        ["AGNI1001"] = (2, 19, "#"),
        ["AGNI1002"] = (2, 18, ";"),
        ["AGNI1003"] = (2, 16, "\"ada"),
        ["AGNI1004"] = (2, 20, "\\q"),
        ["AGNI1005"] = (2, 18, "\\u{110000}"),
        ["AGNI1006"] = (3, 19, "\"total {cents"),
        ["AGNI1007"] = (2, 15, "9223372036854775808"),
        ["AGNI1008"] = (2, 16, "1.0e999"),
        ["AGNI1009"] = (2, 17, "12abc"),
        ["AGNI1010"] = (2, 19, "1__000"),
        ["AGNI1011"] = (2, 17, "007"),
        ["AGNI1101"] = (2, 19, ")"),
        ["AGNI1102"] = (1, 12, ""),
        ["AGNI1103"] = (2, 19, ""),
        ["AGNI1104"] = (2, 20, ""),
        ["AGNI1105"] = (2, 5, "= 5"),
        ["AGNI1106"] = (5, 1, "print(\"bye\")"),
        ["AGNI1107"] = (5, 14, "<"),
        ["AGNI1108"] = (1, 1, "pub"),
        ["AGNI1109"] = (2, 112, ""),
        ["AGNI1110"] = (2, 15, "let"),
        ["AGNI1111"] = (2, 18, ".."),
        ["AGNI1112"] = (1, 13, ""),
        ["AGNI1113"] = (5, 1, "use"),
        ["AGNI1114"] = (3, 5, "total + 1"),
        ["AGNI1115"] = (1, 1, "pub"),
        ["AGNI1116"] = (1, 30, "fn"),
        ["AGNI2001"] = (3, 13, "totl"),
        ["AGNI2002"] = (1, 14, "int"),
        ["AGNI2003"] = (5, 4, "greet"),
        ["AGNI2004"] = (3, 9, "total"),
        ["AGNI2005"] = (2, 22, "\"three\""),
        ["AGNI2006"] = (4, 19, "+"),
        ["AGNI2007"] = (3, 16, "+"),
        ["AGNI2008"] = (3, 5, "total"),
        ["AGNI2009"] = (6, 16, "(1)"),
        ["AGNI2010"] = (3, 13, "total"),
        ["AGNI2011"] = (1, 4, "double"),
        ["AGNI2012"] = (6, 5, "double(4)"),
        ["AGNI2013"] = (3, 16, "if"),
        ["AGNI2014"] = (2, 5, "break"),
        ["AGNI2015"] = (6, 23, "c"),
        ["AGNI2016"] = (2, 9, "Total"),
        ["AGNI2017"] = (1, 8, "(count: Int)"),
        ["AGNI2018"] = (1, 12, "-> Nothing"),
        ["AGNI2019"] = (1, 6, "\"adds {1}\""),
        ["AGNI2020"] = (5, 6, "\"adds\""),
        ["AGNI2021"] = (2, 9, "_"),
        ["AGNI2022"] = (2, 13, "print(\"a\")"),
        ["AGNI2023"] = (2, 5, "let _ ="),
        ["AGNI2024"] = (1, 26, "Nothing"),
        ["AGNI2025"] = (3, 5, "print(\"done\")"),
        ["AGNI2050"] = (2, 20, "9223372036854775807 + 1"),
        ["AGNI2051"] = (2, 12, "total / (10 - 10)"),
        ["AGNI2052"] = (2, 23, "\"\""),
        ["AGNI1150"] = (2, 21, ""),
        ["AGNI1151"] = (3, 5, "let y = 2"),
        ["AGNI1152"] = (3, 5, "42"),
        ["AGNI1153"] = (3, 20, ","),
        ["AGNI1170"] = (1, 9, "\"System.{Math}\""),
        ["AGNI1171"] = (2, 5, "let limit = 10"),
        ["AGNI1172"] = (2, 35, "{ return a }"),
        ["AGNI2100"] = (8, 15, "z"),
        ["AGNI2101"] = (7, 12, "match"),
        ["AGNI2102"] = (5, 8, "Point"),
        ["AGNI2103"] = (3, 5, "x"),
        ["AGNI2104"] = (7, 18, "(x: 1)"),
        ["AGNI2105"] = (9, 9, "Blue"),
        ["AGNI2106"] = (7, 13, "(w)"),
        ["AGNI2107"] = (4, 9, "0"),
        ["AGNI2108"] = (8, 15, "radius"),
        ["AGNI2109"] = (1, 8, "Empty"),
        ["AGNI2110"] = (9, 4, "tax"),
        ["AGNI2111"] = (3, 11, "Node"),
        ["AGNI2200"] = (1, 9, "\"System.Mth\""),
        ["AGNI2201"] = (2, 8, "max"),
        ["AGNI2202"] = (2, 11, "(a: Text, b: Text)"),
        ["AGNI2203"] = (2, 31, "Text"),
        ["AGNI2204"] = (2, 35, "Text"),
        ["AGNI2205"] = (2, 48, "Text"),
        ["AGNI2206"] = (3, 8, "Max"),
        ["AGNI2300"] = (2, 19, "256"),
        ["AGNI2400"] = (9, 22, "find(\"tea\")"),
        ["AGNI2401"] = (9, 18, "parse(\"1\")"),
        ["AGNI2402"] = (9, 5, "save(true)"),
        ["AGNI2403"] = (9, 28, "?"),
        ["AGNI2404"] = (2, 22, "?"),
        ["AGNI2405"] = (2, 17, "None"),
        ["AGNI2406"] = (1, 25, "Result<Int>"),
        ["AGNI2407"] = (1, 28, "??"),
        ["AGNI2600"] = (7, 10, "count"),
        ["AGNI2601"] = (7, 10, "word"),
        ["AGNI2602"] = (7, 10, "mut"),
        ["AGNI2603"] = (6, 14, "1 + 2"),
        ["AGNI2604"] = (8, 11, "word"),
        ["AGNI2605"] = (9, 21, "n"),
        ["AGNI2606"] = (4, 5, "count"),
        ["AGNI2607"] = (1, 1, "mut"),
        ["AGNI2608"] = (3, 18, "frozen"),
        ["AGNI2700"] = (6, 13, "load()"),
        ["AGNI2701"] = (6, 13, "await"),
        ["AGNI2702"] = (6, 13, "await"),
        ["AGNI2703"] = (2, 8, "Delay"),
        ["AGNI2704"] = (1, 15, "mut"),
        ["AGNI2800"] = (7, 14, "noted"),
        ["AGNI2801"] = (2, 14, "result"),
        ["AGNI2802"] = (2, 14, "old"),
        ["AGNI2803"] = (6, 24, "?"),
        ["AGNI2804"] = (2, 5, "requires"),
        ["AGNI2805"] = (3, 5, "requires"),
        ["AGNI2806"] = (3, 9, "requires"),
        ["AGNI2900"] = (2, 17, "[]"),
        ["AGNI2901"] = (2, 17, "Map<Text>"),
        ["AGNI2902"] = (6, 17, "make"),
        ["AGNI2903"] = (4, 9, "orders.push(3)"),
        ["AGNI2904"] = (3, 14, "count"),
        ["AGNI2905"] = (3, 39, "total"),
        ["AGNI2906"] = (6, 13, "same"),
        ["AGNI3000"] = (8, 30, "Parse(\"12\").unwrap()"),
        ["AGNI3001"] = (4, 23, "Quantity"),
        ["AGNI3002"] = (4, 20, "Quantity"),
        ["AGNI3003"] = (4, 29, "parse"),
        ["AGNI3004"] = (4, 30, "0"),
        ["AGNI3005"] = (1, 6, "Count"),
        ["AGNI3006"] = (1, 6, "Quantity"),
        ["AGNI3009"] = (1, 24, "share(value)"),
        ["AGNI3008"] = (1, 27, "/"),
        ["AGNI3007"] = (1, 6, "Small"),
        ["AGNI3010"] = (1, 26, "value > 5 and value < 3"),
        ["AGNI3040"] = (4, 5, "ensures result >= -1"),
        ["AGNI3041"] = (4, 5, "requires items >= 0"),
        ["AGNI3042"] = (2, 4, "with_tip"),
        ["AGNI3043"] = (4, 5, "ensures result >= n"),
        ["AGNI3044"] = (3, 5, "fn Min(a: Int, b: Int) -> Int"),
        ["AGNI3046"] = (null, null, null),
        ["AGNI3047"] = (null, null, null),
        ["AGNI3048"] = (null, null, null),
        ["AGNI3049"] = (2, 5, "id"),
        ["AGNI3080"] = (6, 8, "tax_cents"),
        ["AGNI3081"] = (null, null, null),
        ["AGNI3100"] = (2, 4, "withdraw"),
        ["AGNI3101"] = (null, null, null),
        ["AGNI3102"] = (null, null, null),
        ["AGNI3103"] = (null, null, null),
        ["AGNI3440"] = (3, 5, "requires amount > 0 and amount <= balance"),
        ["AGNI3441"] = (null, null, null),
        ["AGNI3140"] = (2, 12, "forall"),
        ["AGNI3141"] = (2, 25, "n"),
        ["AGNI3142"] = (7, 9, "decreases"),
        ["AGNI3143"] = (4, 9, "decreases"),
        ["AGNI3144"] = (4, 19, "x"),
        ["AGNI3180"] = (7, 13, "zero_times"),
        ["AGNI3181"] = (4, 5, "print(\"checking\")"),
        ["AGNI3182"] = (1, 25, "-> Int"),
        ["AGNI3183"] = (4, 23, ">="),
        ["AGNI3184"] = (5, 5, "??"),
        ["AGNI3185"] = (4, 5, "?"),
        ["AGNI3186"] = (6, 4, "main"),
        ["AGNI3240"] = (2, 17, "64"),
        ["AGNI3380"] = (1, 1, ""),
        ["AGNI3381"] = (4, 5, "ensures result >= 0"),
        ["AGNI3382"] = (2, 4, "half"),
        ["AGNI3383"] = (2, 24, "{\n    return n / 2\n}"),
        ["AGNI3384"] = (3, 18, ""),
        ["AGNI3385"] = (3, 5, "requires n >= 0"),
        ["AGNI3400"] = (7, 13, "stock.on_hand"),
        ["AGNI3401"] = (11, 10, "shop.stock"),
        ["AGNI3402"] = (6, 17, "stock"),
        ["AGNI3403"] = (12, 26, "await"),
        ["AGNI3404"] = (9, 9, "with"),
        ["AGNI3405"] = (6, 14, "stock.on_hand"),
        ["AGNI3406"] = (7, 30, "with"),
        ["AGNI3407"] = (8, 19, "=="),
        ["AGNI3408"] = (7, 5, "stock"),
        ["AGNI3420"] = (6, 18, "parallel"),
        ["AGNI3421"] = (6, 11, "parallel"),
        ["AGNI3422"] = (6, 35, "load(1)"),
        ["AGNI3423"] = (13, 42, "?"),
        ["AGNI3424"] = (8, 40, "total"),
        ["AGNI3425"] = (12, 44, "total"),
        ["AGNI3426"] = (15, 58, "word"),
        ["AGNI3427"] = (6, 22, "parallel"),
        ["AGNI3428"] = (6, 9, "(a, b)"),
        ["AGNI3429"] = (6, 9, "(a, b, c)"),
        ["AGNI3500"] = (5, 8, "Blob"),
        ["AGNI3501"] = (6, 8, "area"),
        ["AGNI3502"] = (9, 9, "requires"),
        ["AGNI3503"] = (1, 14, "Int"),
        ["AGNI3504"] = (4, 21, "Shape"),
        ["AGNI3505"] = (1, 43, "<"),
        ["AGNI3506"] = (2, 37, "x"),
        ["AGNI3507"] = (1, 12, "Int"),
        ["AGNI3510"] = (2, 5, "radius"),
        ["AGNI3511"] = (2, 15, "{"),
        ["AGNI3512"] = (1, 16, "<"),
        ["AGNI3513"] = (1, 21, "?"),
        ["AGNI3514"] = (3, 13, "Box"),
        ["AGNI3515"] = (1, 24, "List<Loop<List<T>>>"),
        ["AGNI3520"] = (1, 19, "yield"),
        ["AGNI3521"] = (1, 13, "Seq<Int>"),
        ["AGNI3522"] = (3, 12, "5"),
        ["AGNI3523"] = (1, 1, "async"),
        ["AGNI3524"] = (1, 8, "mut"),
        ["AGNI3525"] = (2, 5, "ensures"),
        ["AGNI3526"] = (1, 53, "=="),
        ["AGNI3527"] = (1, 29, "s"),
        ["AGNI3528"] = (1, 50, "s"),
        ["AGNI3529"] = (1, 30, "\"no\""),
        ["AGNI3530"] = (3, 9, "decreases"),
        ["AGNI3531"] = (4, 18, "s"),
        ["AGNI3532"] = (1, 14, "<Int, Text>"),
        ["AGNI3533"] = (2, 32, "count"),
        ["AGNI3540"] = (1, 9, "simple"),
        ["AGNI3541"] = (3, 8, "identity"),
        ["AGNI3542"] = (4, 5, "requires"),
        ["AGNI3543"] = (6, 8, "extra"),
        ["AGNI3544"] = (1, 9, "simple"),
        ["AGNI3545"] = (2, 1, "refines"),
        ["AGNI3560"] = (1, 5, "absent"),
        ["AGNI3561"] = (1, 5, "rates"),
        ["AGNI3562"] = (2, 17, "price"),
        ["AGNI3563"] = (2, 19, "helper"),
        ["AGNI3564"] = (4, 18, "Item"),
        ["AGNI3565"] = (2, 27, "Seq<Int>"),
        ["AGNI3610"] = (8, 22, null),
        ["AGNI3611"] = (8, 11, null),
        ["AGNI3612"] = (8, 21, null),
        ["AGNI3613"] = (9, 42, null),
        ["AGNI3614"] = (9, 22, null),
        ["AGNI3615"] = (3, 8, null),
        ["AGNI3616"] = (7, 14, null),
        ["AGNI3617"] = (2, 5, null),
        ["AGNI3618"] = (9, 16, null),
        ["AGNI3619"] = (1, 1, null),
        ["AGNI3690"] = (2, 5, "type Queue<T, U>"),
        ["AGNI3670"] = (1, 13, "\"Humanizer\""),
        ["AGNI3671"] = (1, 13, "\"Humanizer\""),
        ["AGNI3630"] = (4, 5, "ensures result == n + 2"),
        ["AGNI3700"] = (2, 17, "open_database()"),
        ["AGNI3701"] = (4, 26, "\"select id, name from item where name = $1\""),
        ["AGNI3702"] = (2, 19, "sql\"select 1\""),
        ["AGNI3703"] = (4, 69, "{"),
        ["AGNI3704"] = (2, 32, "delete"),
        ["AGNI3705"] = (4, 25, "(sql\"select id, name from item where name = $1\", most: 100)"),
        ["AGNI3706"] = (4, 65, "item"),
        ["AGNI3707"] = (4, 21, "read"),
        ["AGNI3708"] = (4, 23, "db.read(sql\"select id, name from item\", most: 100)"),
        ["AGNI3709"] = (4, 18, "db.read(sql\"select id, name from item\", most: 100)"),
        ["AGNI3710"] = (2, 21, "change"),
        ["AGNI3711"] = (4, 26, "sql\"select id, name from item\""),
        ["AGNI3712"] = (4, 26, "sql\"select id, name from item\""),
        ["AGNI3713"] = (2, 28, "sql\"delete from item where id = $1\""),
        ["AGNI3714"] = (1, 31, "Database"),
        ["AGNI3715"] = (2, 13, "db"),
        ["AGNI3716"] = (4, 32, "0"),
        ["AGNI3717"] = (6, 33, "db.read_one"),
        ["AGNI3718"] = (4, 64, "200_000"),
        ["AGNI3719"] = (8, 35, "find_items(db)"),
        ["AGNI3730"] = (2, 23, "number"),
        ["AGNI3731"] = (2, 5, "transaction"),
        ["AGNI3732"] = (4, 11, "transaction"),
        ["AGNI3733"] = (3, 15, "transaction"),
        ["AGNI3734"] = (4, 9, "return"),
        ["AGNI3735"] = (7, 17, "await"),
        ["AGNI3736"] = (10, 28, "?"),
        ["AGNI3737"] = (3, 20, "db.for_user(\"ann\")"),
        ["AGNI3740"] = (1, 1, ""),
        ["AGNI3755"] = (3, 28, "sql\"delete from item where id = $1\""),
        ["AGNI3770"] = (1, 9, "\"System.Data.Common.DbProviderFactories\""),
        ["AGNI3771"] = (1, 13, "\"Npgsql\""),
        ["AGNI3800"] = (2, 17, "from_json"),
        ["AGNI3801"] = (4, 20, "order"),
        ["AGNI3802"] = (3, 5, "number"),
        ["AGNI3803"] = (2, 16, "as"),
        ["AGNI3804"] = (2, 34, "0"),
        ["AGNI3805"] = (2, 12, "JsonError"),
        ["AGNI3820"] = (2, 13, "password"),
        ["AGNI3821"] = (2, 14, "=="),
        ["AGNI3822"] = (1, 20, "Secret"),
        ["AGNI3823"] = (2, 18, "unwrap"),
        ["AGNI3824"] = (2, 20, "test_secret"),
        ["AGNI3825"] = (6, 12, "first"),
        ["AGNI3826"] = (2, 12, "\"2027-02-29\""),
        ["AGNI3827"] = (2, 12, "text"),
        ["AGNI3863"] = (1, 7, "\"orders\""),
        ["AGNI3864"] = (1, 1, "shared"),
        ["AGNI3865"] = (2, 1, "shared \"Orders\""),
        ["AGNI3866"] = (9, 1, "owned \"orders.customer_id\" also read StockFeed"),
        ["AGNI3867"] = (8, 60, "sql\"select name from item\""),
        ["AGNI3868"] = (8, 110, "$owner"),
        ["AGNI3869"] = (10, 110, "$owner"),
        ["AGNI3870"] = (10, 60, "sql\"select name from item\""),
        ["AGNI3871"] = (5, 1, "owned \"orders.buyer_id\""),
        ["AGNI3872"] = (11, 105, "wanted"),
        ["AGNI3880"] = (2, 1, "get \"/hello\" access public"),
        ["AGNI3881"] = (2, 47, "needs fresh"),
        ["AGNI3882"] = (2, 5, "\"/items/\""),
        ["AGNI3883"] = (2, 5, "\"/health/deep\""),
        ["AGNI3884"] = (6, 22, "public"),
        ["AGNI3885"] = (2, 29, "needs fresh"),
        ["AGNI3886"] = (2, 39, "5000"),
        ["AGNI3887"] = (2, 5, "\"/items/{id}\""),
        ["AGNI3888"] = (3, 10, "count"),
        ["AGNI3889"] = (3, 9, "id"),
        ["AGNI3890"] = (7, 9, "filter"),
        ["AGNI3891"] = (3, 4, "item"),
        ["AGNI3892"] = (8, 1, "get \"/items/{name}\" access public"),
        ["AGNI3893"] = (2, 1, "get"),
        ["AGNI3894"] = (5, 26, "form"),
        ["AGNI3895"] = (2, 1, "get \"/hello\" access public"),
        ["AGNI3896"] = (null, null, null),
        ["AGNI3897"] = (4, 5, "print"),
        ["AGNI3898"] = (2, 5, "log"),
        ["AGNI3899"] = (7, 31, "order"),
        ["AGNI3900"] = (1, 27, "Text"),
        ["AGNI3901"] = (1, 74, "Text"),
        ["AGNI3902"] = (1, 45, "Problem"),
        ["AGNI3903"] = (1, 23, "status"),
        ["AGNI3904"] = (1, 30, "403"),
        ["AGNI3905"] = (1, 34, "\"\""),
        ["AGNI3906"] = (1, 42, "Unknown"),
        ["AGNI3920"] = (2, 17, "read_settings"),
        ["AGNI3921"] = (6, 22, "read_settings"),
        ["AGNI3922"] = (6, 22, "read_settings"),
        ["AGNI3923"] = (7, 22, "read_settings"),
        ["AGNI3924"] = (6, 22, "read_settings"),
        ["AGNI3925"] = (2, 16, "SettingsError"),
        ["AGNI3926"] = (6, 35, "(\"shop\")"),
        ["AGNI3927"] = (10, 22, "read_settings"),
        ["AGNI3930"] = (2, 11, "serve"),
        ["AGNI3931"] = (3, 11, "serve"),
        ["AGNI3932"] = (3, 11, "serve"),
        ["AGNI3933"] = (2, 11, "serve(5)"),
        ["AGNI3934"] = (3, 22, "db"),
        ["AGNI3935"] = (7, 26, "Item?"),
        ["AGNI3936"] = (11, 26, "Result<Item, Trouble>"),
        ["AGNI3937"] = (3, 9, "\"Order {id} saved\""),
        ["AGNI3938"] = (8, 30, "person.name"),
        ["AGNI3939"] = (3, 25, "personal"),
        ["AGNI3940"] = (25, 21, "Calm"),
        ["AGNI3950"] = (21, 22, "User"),
        ["AGNI3960"] = (6, 26, "web\"http://rates.example.com/latest\""),
        ["AGNI3961"] = (6, 39, "country"),
        ["AGNI3962"] = (6, 68, "key"),
        ["AGNI3963"] = (6, 26, "web\"https://prices.example.com/latest\""),
        ["AGNI3964"] = (6, 26, "web\"https://rates.example.com/latest\""),
        ["AGNI3965"] = (7, 26, "address"),
        ["AGNI3966"] = (6, 73, "key"),
        ["AGNI3967"] = (2, 18, "web_get"),
        ["AGNI3968"] = (3, 26, "web_delete"),
        ["AGNI3969"] = (10, 1, "get \"/start\" access public"),
        ["AGNI3970"] = (6, 35, "web_get"),
        ["AGNI3971"] = (3, 9, "web\"https://rates.example.com/latest\""),
        ["AGNI3972"] = (6, 24, "web_get"),
        ["AGNI3980"] = (6, 63, "sql\"select id from agni_sessions\""),
        ["AGNI3981"] = (1, 1, "shared \"item\""),
        ["AGNI3990"] = (6, 33, "maybe"),
        ["AGNI3991"] = (6, 1, "accounts"),
        ["AGNI3992"] = (7, 1, "accounts access Manager sign_up open"),
        ["AGNI3993"] = (10, 1, "accounts access StockFeed sign_up invited"),
        ["AGNI3994"] = (7, 1, "get \"/members\" access Member"),
        ["AGNI3995"] = (19, 11, "serve"),
        ["AGNI3996"] = (6, 47, "device"),
        ["AGNI3997"] = (20, 10, "user"),
        ["AGNI3998"] = (6, 1, "accounts access Manager sign_up invited"),
        ["AGNI3999"] = (13, 1, "on account_message"),
        ["AGNI4000"] = (6, 17, "total()"),
        ["AGNI4001"] = (8, 17, "get_item()"),
        ["AGNI4002"] = (4, 12, "link \"/app/gone.html\""),
        ["AGNI4003"] = (4, 25, "\"/thanks\""),
        ["AGNI4004"] = (1, 8, "\"../site\""),
        ["AGNI4005"] = (1, 1, "static \"site\" at \"/app\" access signed_in"),
        ["AGNI4006"] = (1, 1, "static \"site\" at \"/app\" access signed_in"),
        ["AGNI4007"] = (1, 1, "static \"site\" at \"/app\" access signed_in"),
        ["AGNI4008"] = (1, 1, "static"),
        ["AGNI4009"] = (3, 9, "photo"),
        ["AGNI4010"] = (2, 17, "Files"),
        ["AGNI4011"] = (8, 27, "keep"),
        ["AGNI4012"] = (12, 28, "keep"),
        ["AGNI4030"] = (2, 33, "rows: 20"),
        ["AGNI4031"] = (8, 12, "PageRequest"),
        ["AGNI4032"] = (2, 5, "\"/items?after={after}\""),
        ["AGNI4033"] = (4, 17, "size"),
        ["AGNI4050"] = (2, 22, "test_server"),
        ["AGNI4051"] = (8, 22, "test_server"),
        ["AGNI4052"] = (8, 34, "3"),
        ["AGNI4053"] = (9, 30, "(\"ann@example.com\")"),
        ["AGNI4054"] = (25, 47, "device"),
        ["AGNI4055"] = (25, 54, "Staff"),
        ["AGNI4056"] = (9, 28, "\"ann@example.com\""),
        ["AGNI4057"] = (9, 45, "\"/numbers/1\""),
        ["AGNI4058"] = (9, 71, "3"),
        ["AGNI4059"] = (9, 18, "\"https://rates.example.com\""),
        ["AGNI4060"] = (10, 50, "send"),
        ["AGNI4061"] = (10, 24, "read"),
        ["AGNI4062"] = (8, 15, "Visitor"),
        ["AGNI4070"] = (29, 35, "StockFeed"),
        ["AGNI4071"] = (13, 36, "StockFeed"),
    };

    public static readonly IReadOnlyDictionary<string, string[]> EditArguments = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["AGNI3380"] = ["add-line", "--fn", "biggest", "--text", "requires true"],
        ["AGNI3381"] = ["remove-line", "--fn", "half", "--line", "ensures result >= 0"],
        ["AGNI3382"] = ["add-line", "--fn", "half", "--text", "invariant n > 0"],
        ["AGNI3383"] = ["replace-body", "--fn", "half", "--text", "{ return missing }"],
        ["AGNI3384"] = ["add-line", "--fn", "half", "--text", "requires n >= 0"],
        ["AGNI3385"] = ["add-line", "--fn", "half", "--text", "requires n < 100"],
    };

    public static readonly IReadOnlyDictionary<string, string> ExplainSubjects = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["AGNI3450"] = "0",
        ["AGNI3451"] = "1",
    };

    public static readonly IReadOnlyDictionary<string, string> AssistTasks = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["AGNI3650"] = "add a function",
    };

    public static readonly IReadOnlyDictionary<string, string[]> BuildArguments = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["AGNI3620"] = [],
        ["AGNI3621"] = ["--pack"],
        ["AGNI3622"] = ["--pack"],
        ["AGNI3630"] = ["--pack"],
        ["AGNI3631"] = ["--pack"],
        ["AGNI3755"] = [],
    };

    public static readonly string[] BuildDiagnosticCodes = ["AGNI3630", "AGNI3755"];

    public static readonly string[] ProducedOnlyWithAModel = ["AGNI3651", "AGNI3652", "AGNI3653", "AGNI3654", "AGNI3655", "AGNI3656", "AGNI3657", "AGNI3658"];

    public static readonly string[] NoteCodes = ["AGNI2903", "AGNI3048", "AGNI3049", "AGNI3184", "AGNI3717", "AGNI3718", "AGNI4006"];

    public static readonly string[] ProjectFileCodes =
        ["AGNI3600", "AGNI3601", "AGNI3602", "AGNI3603", "AGNI3604", "AGNI3605", "AGNI3606", "AGNI3607", "AGNI3608", "AGNI3609", "AGNI3676",
        "AGNI3764", "AGNI3765", "AGNI3766", "AGNI3767", "AGNI3768", "AGNI3769", "AGNI3780", "AGNI3781", "AGNI3782"];

    public static bool IsUsageCode(string code) => code == "AGNI3640" || ExplainSubjects.ContainsKey(code) || AssistTasks.ContainsKey(code) || (BuildArguments.ContainsKey(code) && !BuildDiagnosticCodes.Contains(code, StringComparer.Ordinal))
        || ProjectFileCodes.Contains(code, StringComparer.Ordinal);

    public static string Folder => Path.Combine(Repo.Root, "tests", "F04-diagnostics", "Samples");

    public static string[] SampleNames() =>
        [.. Directory.EnumerateFiles(Folder, "*.agni").Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

    public static string CodeOf(string sampleName) => sampleName[..8];

    public static string ExpectedPath(string sampleName) => Path.Combine(Folder, Path.ChangeExtension(sampleName, ".expected.json"));

    public static string Dependencies(string sampleName) => Path.Combine(Folder, Path.ChangeExtension(sampleName, ".files"));

    public static async Task<ProcessResult> AgniOnCopyAsync(CliKit kit, string sampleName, string text, CancellationToken cancellationToken, params string[] options)
    {
        string dependencies = Dependencies(sampleName);
        if (Directory.Exists(dependencies))
        {
            using CliKit moduleKit = CliKit.Open(CodeOf(sampleName));
            await moduleKit.WriteAsync(sampleName, text, cancellationToken).ConfigureAwait(false);
            foreach (string dependency in Directory.EnumerateFiles(dependencies)
                .Where(static path => path.EndsWith(".agni", StringComparison.Ordinal)
                    || path.EndsWith(".baseline.json", StringComparison.Ordinal)))
            {
                string content = await File.ReadAllTextAsync(dependency, cancellationToken).ConfigureAwait(false);
                await moduleKit.WriteAsync(Path.GetFileName(dependency), content, cancellationToken).ConfigureAwait(false);
            }

            foreach (string folder in Directory.EnumerateDirectories(dependencies))
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    string target = Path.Combine(moduleKit.Folder, Path.GetRelativePath(dependencies, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await File.WriteAllBytesAsync(target, await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
                }
            }

            string projectFile = Path.Combine(dependencies, "agni.toml");
            if (File.Exists(projectFile))
            {
                string project = await File.ReadAllTextAsync(projectFile, cancellationToken).ConfigureAwait(false);
                await moduleKit.WriteAsync("agni.toml", project, cancellationToken).ConfigureAwait(false);
            }

            string lockFile = Path.Combine(dependencies, "agni.lock");
            if (File.Exists(lockFile))
            {
                string locked = await File.ReadAllTextAsync(lockFile, cancellationToken).ConfigureAwait(false);
                await moduleKit.WriteAsync("agni.lock", locked, cancellationToken).ConfigureAwait(false);
            }

            string descriptionFile = Path.Combine(dependencies, DatabaseDescription.FileName);
            if (File.Exists(descriptionFile))
            {
                string description = await File.ReadAllTextAsync(descriptionFile, cancellationToken).ConfigureAwait(false);
                await moduleKit.WriteAsync(DatabaseDescription.FileName, description, cancellationToken).ConfigureAwait(false);
            }

            string[] command = CodeOf(sampleName) == "AGNI3740" ? ["database", "check", sampleName, .. options]
                : CodeOf(sampleName) == "AGNI3896" ? ["contracts", sampleName, "--approve", .. options]
                : BuildArguments.TryGetValue(CodeOf(sampleName), out string[]? build) ? ["build", sampleName, .. build, .. options] : ["check", sampleName, .. options];
            ProcessResult result = await moduleKit.AgniAsync(cancellationToken, command).ConfigureAwait(false);
            string prefix = JsonEncodedText.Encode(moduleKit.Folder + Path.DirectorySeparatorChar).ToString();
            string resolvedPrefix = JsonEncodedText.Encode("/private" + moduleKit.Folder + Path.DirectorySeparatorChar).ToString();
            string slashed = JsonEncodedText.Encode(ShownPaths.Slashes(moduleKit.Folder) + "/").ToString();
            string shown = result.Output.Replace(resolvedPrefix, string.Empty, StringComparison.Ordinal).Replace(prefix, string.Empty, StringComparison.Ordinal)
                .Replace(slashed, string.Empty, StringComparison.Ordinal);
            return new ProcessResult(result.ExitCode, shown, result.Error);
        }

        await kit.WriteAsync(sampleName, text, cancellationToken).ConfigureAwait(false);
        string baseline = Path.Combine(Folder, Path.ChangeExtension(sampleName, null) + ".baseline.json");
        if (File.Exists(baseline))
        {
            string approved = await File.ReadAllTextAsync(baseline, cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync(Path.GetFileName(baseline), approved, cancellationToken).ConfigureAwait(false);
        }

        string[] arguments = sampleName.StartsWith("AGNI3081", StringComparison.Ordinal) ? ["contracts", sampleName, "--answer", "add-1-0000=yes", .. options]
            : (sampleName.StartsWith("AGNI3102", StringComparison.Ordinal) || sampleName.StartsWith("AGNI3103", StringComparison.Ordinal)) ? ["contracts", sampleName, "--approve", .. options]
            : sampleName.StartsWith("AGNI3440", StringComparison.Ordinal) ? ["contracts", sampleName, "--approve", "--by", "Asha", .. options]
            : sampleName.StartsWith("AGNI3441", StringComparison.Ordinal) ? ["contracts", sampleName, "--approve", "--by", "Asha", "--seen", "withdraw-says-nothing-0000", .. options]
            : EditArguments.TryGetValue(CodeOf(sampleName), out string[]? edit) ? ["edit", sampleName, .. edit, .. options]
            : ExplainSubjects.TryGetValue(CodeOf(sampleName), out string? subject) ? ["explain", sampleName + ":" + subject, .. options]
            : CodeOf(sampleName) == "AGNI3640" ? ["run", sampleName, "--no-cache", .. options]
            : AssistTasks.TryGetValue(CodeOf(sampleName), out string? task) ? ["assist", sampleName, task, .. options]
            : ["check", sampleName, .. options];
        return await kit.AgniAsync(cancellationToken, arguments).ConfigureAwait(false);
    }

    public static async Task<string> ReadSampleAsync(string sampleName, CancellationToken cancellationToken) =>
        (await File.ReadAllTextAsync(Path.Combine(Folder, sampleName), cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");

    public static bool HasMachineSafeFix(JsonElement root)
    {
        if (!root.TryGetProperty("diagnostics", out JsonElement diagnostics))
        {
            return false;
        }

        foreach (JsonElement diagnostic in diagnostics.EnumerateArray())
        {
            foreach (JsonElement fix in diagnostic.GetProperty("fixes").EnumerateArray())
            {
                if (fix.GetProperty("machineSafe").GetBoolean())
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static async Task<FixResult> ApplySafeFixesAsync(string sampleName, string text, CancellationToken cancellationToken)
    {
        string dependencies = Dependencies(sampleName);
        if (Directory.Exists(dependencies))
        {
            string path = Path.Combine(dependencies, sampleName);
            CheckedProgram program = await ProgramLoader.LoadAsync(path, text, cancellationToken, database: await DatabaseOfAsync(dependencies, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            return FixApplier.Apply(program.EntryFile.Tree.File, program.AllDiagnostics);
        }

        SyntaxTree tree = Parser.Parse(new SourceFile(sampleName, text));
        CheckedFile file = Checker.Check(tree);
        return FixApplier.Apply(tree.File, file.AllDiagnostics);
    }

    private static async Task<DatabaseSettings?> DatabaseOfAsync(string folder, CancellationToken cancellationToken)
    {
        string path = Path.Combine(folder, "agni.toml");
        if (!File.Exists(path))
        {
            return null;
        }

        string text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        if (ProjectFileReader.Read(path, text).Project?.Database is not { } database)
        {
            return null;
        }

        string descriptionPath = Path.Combine(folder, DatabaseDescription.FileName);
        DatabaseDescription? description = File.Exists(descriptionPath)
            ? DatabaseDescription.Read(await File.ReadAllTextAsync(descriptionPath, cancellationToken).ConfigureAwait(false)).Description
            : null;
        return new DatabaseSettings(database.Engine, database.Changes, description);
    }
}
