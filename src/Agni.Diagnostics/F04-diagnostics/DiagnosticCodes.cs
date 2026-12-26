namespace Agni.Diagnostics;

public sealed record DiagnosticCodeInfo(string Code, string Title, string Explanation);

public static class DiagnosticCodes
{
    public static readonly DiagnosticCodeInfo NoPackagesAllowed = new(
        "AGNI0001",
        "No packages allowed",
        "The Agni compiler is built only from what ships inside the .NET SDK. A project referenced a NuGet "
        + "package, which is not allowed in product code or test code. Remove the package reference.");

    public static readonly DiagnosticCodeInfo UnknownCharacter = new(
        "AGNI1001",
        "Unknown character",
        "This character is not part of any Agni word, number or symbol. Outside text and comments, Agni uses only "
        + "plain English letters, digits, spaces and its own symbols. Delete the character, or put it inside a text "
        + "in double quotes.");

    public static readonly DiagnosticCodeInfo SemicolonNotUsed = new(
        "AGNI1002",
        "Semicolons are not used",
        "In Agni a statement ends at the end of its line, so no semicolon is needed. Delete the semicolon. "
        + "To put two statements on separate lines, start a new line.");

    public static readonly DiagnosticCodeInfo TextNotClosed = new(
        "AGNI1003",
        "Text not closed",
        "A text started with a double quote but the line ended before the closing double quote. A text must "
        + "end on the line where it starts. Add the closing double quote.");

    public static readonly DiagnosticCodeInfo UnknownEscape = new(
        "AGNI1004",
        "Unknown escape in text",
        "Inside a text, a backslash starts an escape. The escapes are \\\" for a double quote, \\\\ for a backslash, "
        + "\\n for a new line, \\t for a tab, \\{ for an opening brace, \\} for a closing brace and \\u{...} for any character by its number. "
        + "Use one of these, or write \\\\ to keep the backslash itself.");

    public static readonly DiagnosticCodeInfo BadCharacterEscape = new(
        "AGNI1005",
        "Bad character number in text",
        "The escape \\u{...} inserts one character by its Unicode number, written as one to six hexadecimal digits "
        + "between braces, for example \\u{1F600}. The number must name a real character: at most 10FFFF, and not "
        + "in the range D800 to DFFF.");

    public static readonly DiagnosticCodeInfo TextInsertNotClosed = new(
        "AGNI1006",
        "Inserted value not closed",
        "Inside a text, { starts a value to insert, such as \"total {cents}\". The line ended before the closing }. "
        + "Close the inserted value with } and the text with a double quote, or write \\{ for a plain brace.");

    public static readonly DiagnosticCodeInfo WholeNumberTooBig = new(
        "AGNI1007",
        "Whole number too big",
        "A whole number (Int) is 64 bits. The largest is 9223372036854775807 and the smallest is "
        + "-9223372036854775808. Use a smaller number.");

    public static readonly DiagnosticCodeInfo DecimalNumberTooBig = new(
        "AGNI1008",
        "Decimal number too big",
        "This Float is larger than the largest 64-bit Float, about 1.8e308, so it cannot be stored. Use a smaller number.");

    public static readonly DiagnosticCodeInfo MalformedNumber = new(
        "AGNI1009",
        "Number written wrongly",
        "Agni writes numbers as 42, 1_000_000, 0xFF, 0b1010, 3.14, 1.5e3 or 1.5e-3. A number may not be "
        + "followed directly by letters, hexadecimal numbers start with 0x, binary numbers with 0b, and an exponent "
        + "is written with a small e after a decimal point, as in 1.0e3.");

    public static readonly DiagnosticCodeInfo MisplacedUnderscore = new(
        "AGNI1010",
        "Misplaced underscore in a number",
        "An underscore in a number only groups digits, so it must stand between two digits, as in 1_000_000. "
        + "Remove underscores at the start or end, next to a point or prefix, or doubled.");

    public static readonly DiagnosticCodeInfo LeadingZero = new(
        "AGNI1011",
        "Number starts with zero",
        "A number may not start with 0 when more digits follow before its point, as in 007 or 007.5, because in "
        + "some languages that spelling means a different number. Remove the leading zeros: write 7 or 7.5. "
        + "The number 0 itself, decimals such as 0.5, and 0x and 0b numbers are fine.");

    public static readonly DiagnosticCodeInfo UnexpectedToken = new(
        "AGNI1101",
        "Unexpected word or symbol",
        "The parser found a word or symbol that does not fit here, so it skipped it and carried on. "
        + "Remove it, or check the line for a typing slip.");

    public static readonly DiagnosticCodeInfo MissingToken = new(
        "AGNI1102",
        "Something is missing",
        "A word, name or symbol that the line needs is not there, for example the ':' between a parameter "
        + "and its type. The parser carried on as if it were there. Add it.");

    public static readonly DiagnosticCodeInfo MissingClosingBracket = new(
        "AGNI1103",
        "Missing closing bracket",
        "A '(', '[' or '{' was opened but never closed. Every opening bracket needs its closing partner. "
        + "A missing ')' or ']' can be added automatically; for a missing '}', check where the block should end.");

    public static readonly DiagnosticCodeInfo ExpectedExpression = new(
        "AGNI1104",
        "A value is missing",
        "The parser expected a value here, such as a number, a name, a call or a text in quotes, "
        + "but found something else or the end of the line. A lone '_' is not a value either: it only ignores a "
        + "result on purpose, as in 'let _ = save(file)'.");

    public static readonly DiagnosticCodeInfo ExpectedStatement = new(
        "AGNI1105",
        "Not a statement",
        "A line inside a block must start like a statement: let, var, return, if, while, for, assert, a call, "
        + "or a change such as 'count += 1'. The parser skipped the rest of this line.");

    public static readonly DiagnosticCodeInfo ExpectedItem = new(
        "AGNI1106",
        "Not a declaration",
        "At the top level of a file only 'use' lines and declarations such as 'fn' and 'test' may appear. "
        + "Statements belong inside a function's braces. The parser skipped the rest of this line.");

    public static readonly DiagnosticCodeInfo ComparisonsDoNotChain = new(
        "AGNI1107",
        "Comparisons do not chain",
        "In Agni a comparison such as 'a < b < c' is not allowed, because it is easy to misread. "
        + "Write the two comparisons separately and join them with 'and': 'a < b and b < c'.");

    public static readonly DiagnosticCodeInfo NotYetSupported = new(
        "AGNI1108",
        "Not yet supported in this version",
        "This part of the language is designed but is not built in this version of the compiler yet. "
        + "Agni kept the text unchanged and carried on checking the rest of the file.");

    public static readonly DiagnosticCodeInfo NestingTooDeep = new(
        "AGNI1109",
        "Nested too deeply",
        "Brackets, blocks or patterns are nested inside each other more than about 100 levels deep, more than the "
        + "compiler can follow. Only real nesting counts: a long flat chain such as a + b + c, a run of '-' or 'not', "
        + "or many 'else if' branches is fine. Move the inner part into a 'let' or a helper function.");

    public static readonly DiagnosticCodeInfo ExpectedEndOfLine = new(
        "AGNI1110",
        "One statement per line",
        "A statement ends at the end of its line, and there are no semicolons. "
        + "Something else starts on the same line after a complete statement. Move it to a line of its own.");

    public static readonly DiagnosticCodeInfo RangesDoNotChain = new(
        "AGNI1111",
        "Ranges do not chain",
        "A range is written 'a..b' with exactly two ends. 'a..b..c' is not allowed.");

    public static readonly DiagnosticCodeInfo ExpectedType = new(
        "AGNI1112",
        "A type is missing",
        "The parser expected a type here, such as Int, Text or List<Int>.");

    public static readonly DiagnosticCodeInfo UseLineAfterDeclaration = new(
        "AGNI1113",
        "'use' lines come first",
        "All 'use' lines of a file come before its first declaration. Move this line to the top of the file.");

    public static readonly DiagnosticCodeInfo CannotAssign = new(
        "AGNI1114",
        "This cannot be changed with '='",
        "The left side of '=', '+=', '-=', '*=', '/=' or '%=' must be a name, a field such as 'order.total', "
        + "or an element such as 'prices[i]'. Something else is on the left side here.");

    public static readonly DiagnosticCodeInfo PubNotAllowed = new(
        "AGNI1115",
        "'pub' does not apply here",
        "'pub' makes a declaration visible to other files. It does not apply to this kind of declaration. "
        + "Remove 'pub'.");

    public static readonly DiagnosticCodeInfo OneDeclarationPerLine = new(
        "AGNI1116",
        "One declaration per line",
        "Each declaration, such as 'fn' or 'test', and each 'use' line starts on a line of its own. Here a second "
        + "one starts on the same line as the one before it. Start it on a new line.");

    public static readonly DiagnosticCodeInfo ExpectedPattern = new(
        "AGNI1150",
        "A pattern is missing",
        "Each arm of a 'match' starts with a pattern, then '=>'. A pattern is '_' (anything), a name (anything, kept "
        + "under that name), a whole number, a text in quotes, true or false, or a case such as Circle(r) whose fields "
        + "are patterns too, as in Err(NotFound(name)). 'else =>' handles everything the other arms leave. Decimals and "
        + "texts with inserted values cannot be patterns.");

    public static readonly DiagnosticCodeInfo ExpectedField = new(
        "AGNI1151",
        "Not a field",
        "Inside the braces of a record, each line is a field, written 'name: Type', or a function that belongs to the "
        + "record, written with 'fn'. This line is neither, so the parser skipped it.");

    public static readonly DiagnosticCodeInfo ExpectedCase = new(
        "AGNI1152",
        "Not a case",
        "Inside the braces of a choice, each case is a capitalised name, with its fields in brackets if it has any, "
        + "as in 'Circle(radius: Float)' or 'Empty'. Cases are separated by a comma or a line break. This is not a case, "
        + "so the parser skipped it.");

    public static readonly DiagnosticCodeInfo CommaAfterArm = new(
        "AGNI1153",
        "No comma after a match arm",
        "The arms of a 'match' are written one per line, so no comma is needed between them. Delete the comma; the fix "
        + "does this.");

    public static readonly DiagnosticCodeInfo ForeignNeedsTypeName = new(
        "AGNI1170",
        "'foreign' needs the .NET type's name",
        "A 'foreign' block names the .NET type whose methods it binds, written out in full in double quotes, as in "
        + "foreign \"System.Math\" { fn Max(a: Int, b: Int) -> Int }. The name is plain text: it cannot insert values "
        + "with { }. Write the full name of the type, with its namespace.");

    public static readonly DiagnosticCodeInfo ForeignOnlyFunctionLines = new(
        "AGNI1171",
        "Only 'type' and 'fn' lines inside 'foreign'",
        "A 'type' line names an opaque .NET object. A 'fn' line binds a .NET member and gives its Agni parameter and result types. "
        + "Move other code out of the block.");

    public static readonly DiagnosticCodeInfo ForeignFunctionHasBody = new(
        "AGNI1172",
        "A binding has no body",
        "A 'fn' line inside a 'foreign' block only describes a .NET method that already exists, so it has no { } "
        + "block of its own. The fix removes the block.");

    public static readonly DiagnosticCodeInfo UnknownName = new(
        "AGNI2001",
        "Unknown name",
        "This name is not declared anywhere the code can see it: not as a function in this file, a parameter,"
        + " or a 'let' or 'var' earlier in this block or an enclosing one. Check the spelling, or declare it "
        + "first. When one declared name is very close, the fix replaces it.");

    public static readonly DiagnosticCodeInfo UnknownType = new(
        "AGNI2002",
        "Unknown type",
        "This type name is not known. The built-in types are Int, Float, Bool, Text, Byte and Nothing. Type "
        + "names start with a capital letter, so 'int' is an error whose fix writes 'Int'. Check the spelling.");

    public static readonly DiagnosticCodeInfo FunctionDeclaredTwice = new(
        "AGNI2003",
        "Function declared twice",
        "Two functions in a file may not share a name, and a function may not take the name of a built-in "
        + "such as print. Agni has no overloading, so every call names exactly one function. This also means a "
        + "file has at most one 'main'. Rename one of them.");

    public static readonly DiagnosticCodeInfo NameAlreadyUsed = new(
        "AGNI2004",
        "Name already used",
        "Inside one function a name can mean only one thing. A parameter, 'let', 'var' or loop value may not "
        + "reuse a name that is already visible there, including the name of a function. Choose a different "
        + "name.");

    public static readonly DiagnosticCodeInfo TypeMismatch = new(
        "AGNI2005",
        "Type mismatch",
        "A value of one type is used where another type is needed, for example Text passed to a parameter of "
        + "type Int, or an 'if' condition that is not a Bool. Agni never converts a value to another type by "
        + "itself. Change the value or the declared type so that they agree.");

    public static readonly DiagnosticCodeInfo IntAndFloatMixed = new(
        "AGNI2006",
        "Int and Float mixed",
        "Whole numbers (Int) and decimal numbers (Float) are never mixed or converted silently, because that "
        + "can lose precision without anyone noticing. Write the conversion out: '.to_float()' turns an Int "
        + "into a Float, and '.round()' turns a Float into the nearest Int.");

    public static readonly DiagnosticCodeInfo OperatorNotForType = new(
        "AGNI2007",
        "Operator does not apply to this type",
        "This operator does not work on values of this type. '+ - * / %' work on two Ints or two Floats; "
        + "'and', 'or' and 'not' work on Bools; '< <= > >=' compare two numbers or two Bytes. Text is joined by "
        + "inserting values, as in \"{a}{b}\", not with '+', and texts are not put in order with '<' or '>', "
        + "because the order of texts depends on language and country: the function compare_text orders them in "
        + "one fixed way. Bytes can be compared but have no arithmetic; turn one into an Int with '.to_int()'.");

    public static readonly DiagnosticCodeInfo CannotChange = new(
        "AGNI2008",
        "This value cannot be changed",
        "Only a variable declared with 'var' can be given a new value with '=', '+=' and the like. A 'let' "
        + "value, a parameter, a loop value and a function never change. Declare the value with 'var' if it "
        + "must change.");

    public static readonly DiagnosticCodeInfo WrongArgumentCount = new(
        "AGNI2009",
        "Wrong number of arguments",
        "A call must give exactly one value for each parameter of the function, in order. Add or remove "
        + "arguments.");

    public static readonly DiagnosticCodeInfo NotAFunction = new(
        "AGNI2010",
        "Not a function",
        "Only a function can be called with '( )'. This name is a value, not a function.");

    public static readonly DiagnosticCodeInfo MissingReturn = new(
        "AGNI2011",
        "Missing return",
        "A function that says it gives back a value ('-> Type') must end with 'return'. An 'if' with an "
        + "'else' in which every branch ends with 'return' also counts. Here the end of the function can be "
        + "reached without one.");

    public static readonly DiagnosticCodeInfo UnusedResult = new(
        "AGNI2012",
        "Unused result",
        "This line computes a value and then throws it away. A call whose function gives back a value must "
        + "use that value, for example by storing it with 'let' or passing it on. Only calls that give back "
        + "Nothing stand alone. To ignore a result on purpose, write 'let _ = ' in front, as in "
        + "'let _ = save(file)'. Often 'return' was meant instead, so both are only suggested, never applied by "
        + "themselves.");

    public static readonly DiagnosticCodeInfo IfWithoutElseHasNoValue = new(
        "AGNI2013",
        "'if' without 'else' gives no value",
        "An 'if' used as a value must have an 'else', so that there is a value whichever way the condition "
        + "goes. Add an 'else' block whose last line is the other value.");

    public static readonly DiagnosticCodeInfo OutsideLoop = new(
        "AGNI2014",
        "'break' or 'continue' outside a loop",
        "'break' and 'continue' only work inside a 'while' or 'for' loop. Remove it, or use 'return' to leave"
        + " the function.");

    public static readonly DiagnosticCodeInfo ArgumentNameMismatch = new(
        "AGNI2015",
        "Argument name does not match",
        "An argument written with a name, as in 'f(count: 3)', must use the name of the parameter in that "
        + "position. Use the parameter's name, or leave the name out.");

    public static readonly DiagnosticCodeInfo NameStyle = new(
        "AGNI2016",
        "Name written in the wrong style",
        "Functions, parameters and values are named lower_case_with_underscores, and only types start with a "
        + "capital letter, so a reader can tell them apart at a glance. This is an error. Rename it, for example "
        + "'Total' to 'total' or 'CountItems' to 'count_items'; when the new spelling is clear, the fix renames "
        + "every use as well.");

    public static readonly DiagnosticCodeInfo MainShape = new(
        "AGNI2017",
        "Wrong shape for 'main'",
        "A program starts at 'main', which is written 'fn main()' or 'fn main() -> Int', with 'async' in front when it "
        + "waits; the Int becomes the program's exit code. 'main' takes no parameters and gives back nothing or an Int.");

    public static readonly DiagnosticCodeInfo NothingReturnWritten = new(
        "AGNI2018",
        "'-> Nothing' is not written",
        "A function that gives nothing back simply has no '-> Type'. Writing '-> Nothing' is a second way to say "
        + "the same thing, so it is not allowed; the fix removes it. 'Nothing' is still used inside other types, "
        + "as in Result<Nothing, E>.");

    public static readonly DiagnosticCodeInfo TestNameNotFixed = new(
        "AGNI2019",
        "Test name must be fixed text",
        "A test's name is plain fixed text in double quotes, so a test can always be found by its name. It cannot "
        + "insert values with '{ }'. Write the name out in full.");

    public static readonly DiagnosticCodeInfo TestNameUsedTwice = new(
        "AGNI2020",
        "Two tests with the same name",
        "Every test in a file needs its own name, so that a test can be found and reported by its name. Rename "
        + "one of the tests.");

    public static readonly DiagnosticCodeInfo UnderscoreNotAName = new(
        "AGNI2021",
        "'_' is not a name",
        "A lone '_' means 'I do not need this value'. It is used in 'let _ = save(file)' to ignore a result on "
        + "purpose. It never names a value, so it cannot be a 'var' variable or a loop value, and it cannot be "
        + "read.");

    public static readonly DiagnosticCodeInfo NoValueToUse = new(
        "AGNI2022",
        "No value to use",
        "A function that has no '-> Type', such as 'print', gives nothing back, so there is no result to store, "
        + "pass on, compare or insert into a text. 'let x = print(\"a\")' is therefore an error. Call such a "
        + "function on a line of its own, as in 'print(\"a\")'. The same holds for 'return say_hello()' in a function "
        + "that gives nothing back: the fix calls 'say_hello()' on its own line and writes 'return' on the next.");

    public static readonly DiagnosticCodeInfo NothingToIgnore = new(
        "AGNI2023",
        "Nothing to ignore",
        "'let _ = ' throws away a result on purpose. A function that has no '-> Type', such as 'print', gives no "
        + "result, so there is nothing to throw away, and writing 'let _ = ' in front suggests it was thought to "
        + "give one. Call such a function on a line of its own; the fix removes 'let _ = '.");

    public static readonly DiagnosticCodeInfo NothingIsNotAValueType = new(
        "AGNI2024",
        "'Nothing' is not the type of a value",
        "'Nothing' means 'there is no answer', so no value ever has this type. A parameter, a 'let' value or a "
        + "'var' variable therefore cannot be declared as Nothing. A function that gives nothing back simply has no "
        + "'-> Type'. 'Nothing' is written only inside Result<Nothing, E>, for an action that can fail but has no "
        + "answer when it works. Give the value a real type such as Int or Text, or remove it.");

    public static readonly DiagnosticCodeInfo LineNeverRuns = new(
        "AGNI2025",
        "This line can never run",
        "The line above always leaves: it is a 'return', 'break' or 'continue', or an 'if' or 'match' in which every "
        + "branch leaves. So the lines after it in the same block can never run. Delete them, or move them above the "
        + "line that leaves; the fix deletes them.");

    public static readonly DiagnosticCodeInfo WrittenNumbersOverflow = new(
        "AGNI2050",
        "Written numbers overflow",
        "An Int holds whole numbers from -9223372036854775808 to 9223372036854775807. This sum, difference, product, "
        + "division or minus sign uses only written numbers, and its answer is outside that range, so the line would "
        + "always stop the program when it runs. It is refused before it runs, as Rust, Go and C# do. Change the numbers "
        + "so the answer fits. To test what happens on overflow, hold one of the numbers in a 'let' or a parameter.");

    public static readonly DiagnosticCodeInfo WrittenDivisionByZero = new(
        "AGNI2051",
        "Division by zero in written numbers",
        "This '/' or '%' divides by a divisor made only of written numbers, such as '0' or '5 - 5', that works out to 0, "
        + "so the line would always stop the program when it runs. It is refused before it runs, as Rust, Go and C# do. "
        + "Divide by a number other than 0. To test what happens on a division by zero, hold the divisor in a 'let' or a "
        + "parameter.");

    public static readonly DiagnosticCodeInfo EmptyTextToFind = new(
        "AGNI2052",
        "Empty text to look for",
        "'.split(\"\")' and '.replace(\"\", ...)' look for an empty text, which has no clear meaning, so the line would always "
        + "stop the program when it runs. Write the text to look for. To read a text one character at a time, use t[i].");

    public static readonly DiagnosticCodeInfo UnknownField = new(
        "AGNI2100",
        "Unknown field",
        "This record or case has no field with this name. Check the spelling against the declaration; when one field "
        + "name is very close, the fix uses it.");

    public static readonly DiagnosticCodeInfo MissingCase = new(
        "AGNI2101",
        "A case is not handled",
        "A 'match' must handle every case of the value it looks at, so that no value can slip through unnoticed. "
        + "The message names each case that no arm handles. Add an arm for each one, or an 'else =>' arm for all of "
        + "them; the fix adds an arm for each missing case for you to fill in.");

    public static readonly DiagnosticCodeInfo TypeDeclaredTwice = new(
        "AGNI2102",
        "Name of a type or case used twice",
        "Inside one file every record, choice and case has its own name, because a case is written by its bare name, "
        + "as in Circle(radius: 2.0). A built-in type name such as Int or Text cannot be used either. Rename one of them.");

    public static readonly DiagnosticCodeInfo FieldDeclaredTwice = new(
        "AGNI2103",
        "Field declared twice",
        "Inside one record or case every field has its own name, so that 'line.name' means exactly one field. Rename "
        + "one of the fields.");

    public static readonly DiagnosticCodeInfo FieldsNotGiven = new(
        "AGNI2104",
        "Fields not given as declared",
        "A record or case value is made by giving every field once, with its name written, in the order of the "
        + "declaration, as in Line(name: \"tea\", cents: 250). A case without fields is written by its name alone, as "
        + "in Empty. Add, remove or reorder the fields so that they match the declaration.");

    public static readonly DiagnosticCodeInfo UnknownCase = new(
        "AGNI2105",
        "Not a case of this value",
        "In a 'match', a pattern such as Circle(r) must name a case of the value being matched. This name is not one "
        + "of its cases: it is misspelt, or it belongs to another choice or record. When one case name is very close, "
        + "the fix uses it.");

    public static readonly DiagnosticCodeInfo PatternFieldCount = new(
        "AGNI2106",
        "Wrong number of fields in a pattern",
        "A case in a pattern lists one pattern for each of its fields, in the declared order, as in Circle(r) for "
        + "Circle(radius: Float). Use '_' for a field you do not need. A case without fields is written without "
        + "brackets.");

    public static readonly DiagnosticCodeInfo ArmNeverRuns = new(
        "AGNI2107",
        "This arm can never run",
        "Every value that this arm's pattern matches is already handled by an arm above it, so this arm can never be "
        + "chosen. This is usually a mistake in the order of the arms. Remove the arm, or move it above the arm that "
        + "hides it.");

    public static readonly DiagnosticCodeInfo ChoiceFieldRead = new(
        "AGNI2108",
        "A choice has no fields to read with '.'",
        "A choice value is one of several cases, and each case has its own fields, so 'shape.radius' could ask for a "
        + "field the value does not have. Use 'match' to find out which case it is; the pattern then names the fields, "
        + "as in 'Circle(r) => r'.");

    public static readonly DiagnosticCodeInfo ChoiceWithoutCases = new(
        "AGNI2109",
        "A choice needs at least one case",
        "A choice says that a value is exactly one of several cases. With no cases, no value of it could ever be made. "
        + "Add the cases between the braces, or remove the choice.");

    public static readonly DiagnosticCodeInfo FunctionNamedLikeMember = new(
        "AGNI2110",
        "Function named like a function of a record or keeper",
        "Inside a function of a record or keeper, a call by the bare name, as in 'tax()', finds its own function first. "
        + "So that such a call never has two meanings, a function outside it may not have the same name as a "
        + "function of a record or keeper in the same file. Rename one of them.");

    public static readonly DiagnosticCodeInfo RecordContainsItself = new(
        "AGNI2111",
        "A record contains itself",
        "A record value holds a value for every field. When a field holds the record itself, directly or through "
        + "other records, making one value needs another one first, without end, so no value of it could ever be made. "
        + "Remove the field, make it optional ('Node?'), or hold a choice that has a case without it.");

    public static readonly DiagnosticCodeInfo ForeignTypeNotFound = new(
        "AGNI2200",
        ".NET type not found",
        "The name after 'foreign' must be a public type of the .NET reference libraries that the program is built "
        + "against, written in full with its namespace and with the same capital letters, as in \"System.IO.File\". "
        + "When a type with a similar name exists, the message names it.");

    public static readonly DiagnosticCodeInfo ForeignMemberNotFound = new(
        "AGNI2201",
        ".NET method not found",
        "The name after 'fn' inside a 'foreign' block must be the exact name of a public method of the .NET type, "
        + "with the same capital letters, as in 'ReadAllText'. When a name differs only in capital letters, the "
        + "message names it.");

    public static readonly DiagnosticCodeInfo ForeignNoMatchingOverload = new(
        "AGNI2202",
        "No .NET method with these parameters",
        "A binding must match one real .NET method exactly. The .NET type has methods of this name, but none takes "
        + "parameters of these types in this order. Agni's Int is System.Int64, Float is System.Double, Bool is "
        + "System.Boolean, Text is System.String and Byte is System.Byte. The message lists the methods Agni can "
        + "bind; when exactly one fits the number of parameters, the fix rewrites the line to match it.");

    public static readonly DiagnosticCodeInfo ForeignReturnTypeWrong = new(
        "AGNI2203",
        "Wrong type given back",
        "The .NET method exists with these parameters, but it gives back a different type from the one written "
        + "after '->', or gives back nothing. Write the Agni type that matches what the method gives back; when it "
        + "gives back nothing, leave out '->' and the type.");

    public static readonly DiagnosticCodeInfo ForeignResultMayBeAbsent = new(
        "AGNI2204",
        ".NET may give back no value",
        "A .NET method that gives back text, or another object, may give back no value at all (null) unless .NET "
        + "promises otherwise. Agni treats every such result as 'may be absent', so the binding must say so with '?', "
        + "as in '-> Text?', and the absent case is then handled where the binding is called.");

    public static readonly DiagnosticCodeInfo ForeignFailureType = new(
        "AGNI2205",
        "A binding fails with ForeignError",
        "When a binding gives back 'Result', its failure type is always 'ForeignError', the failure value an error "
        + "thrown by .NET becomes, as in '-> Result<Text, ForeignError>'.");

    public static readonly DiagnosticCodeInfo ForeignBindingNamedTwice = new(
        "AGNI2206",
        "Binding name already used",
        "Every call in Agni names exactly one function, so a file cannot have two bindings, or a binding and a "
        + "function, with the same name. Keep one of them.");

    public static readonly DiagnosticCodeInfo ForeignNotCompared = new(
        "AGNI2207",
        "Binding not compared with .NET",
        "This command checked the binding's spelling and types but did not open the .NET reference libraries, so it "
        + "could not compare the binding with the real method. 'agni build' and 'agni run' compare every binding.");

    public static readonly DiagnosticCodeInfo NumberDoesNotFitByte = new(
        "AGNI2300",
        "Number does not fit in a Byte",
        "A whole number written in the code becomes a Byte where a Byte is expected, as in 'let b: Byte = 65', "
        + "but only when it is from 0 to 255. Write a number in that range. A number worked out by the program "
        + "is an Int and is never turned into a Byte by itself.");

    public static readonly DiagnosticCodeInfo AbsentValueNotHandled = new(
        "AGNI2400",
        "Absent value not handled",
        "A value of type 'T?' may be absent (None). It cannot be used as a plain T until the absent case is handled: "
        + "with 'match' (Some(x) => ..., None => ...), by passing the absence on to the caller with '?' in a function "
        + "that itself gives back a 'T?', or with '.unwrap()', which stops the program when the value is absent.");

    public static readonly DiagnosticCodeInfo FailureNotHandled = new(
        "AGNI2401",
        "Failure not handled",
        "A value of type 'Result<T, E>' is either a success (Ok) or a failure (Err). It cannot be used as a plain T "
        + "until the failure is handled: with 'match' (Ok(x) => ..., Err(e) => ...), or by passing the failure on to "
        + "the caller with '?' in a function that itself gives back a Result with the same failure type.");

    public static readonly DiagnosticCodeInfo ResultIgnored = new(
        "AGNI2402",
        "Failure ignored",
        "This call can fail, and its Result is thrown away, so a failure would go unnoticed. Handle it with 'match', "
        + "pass it on with '?', or, if ignoring the failure is really intended, write 'let _ = ' in front.");

    public static readonly DiagnosticCodeInfo NowhereToPassOn = new(
        "AGNI2403",
        "'?' cannot pass this on here",
        "'?' ends the function early and hands an absent value or a failure to the caller. That only works when the "
        + "function's own result can carry it: a 'T?' function can pass on an absent value, and a function giving back "
        + "'Result<U, E>' can pass on a failure of the same type E or convert it with a matching 'from' case. Otherwise handle the value here with 'match'.");

    public static readonly DiagnosticCodeInfo NothingToPassOn = new(
        "AGNI2404",
        "'?' on a value that cannot be absent or fail",
        "'?' passes on an absent value or a failure. It is written after a value of type 'T?' or 'Result<T, E>'. "
        + "This value is neither, so there is nothing to pass on; remove the '?'.");

    public static readonly DiagnosticCodeInfo CaseTypeNotKnown = new(
        "AGNI2405",
        "Type of None, Ok or Err not known",
        "'None', 'Ok(...)' and 'Err(...)' do not say the whole type by themselves: 'None' could be absent of any type, "
        + "and 'Ok(5)' could fail with any failure type. Write the type where the value is kept, as in "
        + "'let found: Int? = None' or 'let answer: Result<Int, Text> = Ok(5)', or use the value where its type is known.");

    public static readonly DiagnosticCodeInfo ResultTypeShape = new(
        "AGNI2406",
        "Result takes two types",
        "'Result' is written with two types: what a success gives and what a failure gives, as in 'Result<Int, Text>'. "
        + "A success that gives nothing back is written 'Result<Nothing, E>'. The failure type cannot be Nothing.");

    public static readonly DiagnosticCodeInfo AbsentTwice = new(
        "AGNI2407",
        "A value cannot be absent twice",
        "'T?' is a value that may be absent. It cannot itself be absent a second time, so 'Int??' is not a type; "
        + "'??' is only the proof hole. When a missing value needs a reason, such as 'not looked up' and 'looked up, "
        + "nothing stored', write a choice whose cases say why it is missing.");

    public static readonly DiagnosticCodeInfo MutMissingAtCall = new(
        "AGNI2600",
        "'mut' missing at the call",
        "A function that changes a value in place says so with 'mut', and the call says so too, so a reader sees every "
        + "change where it happens: 'add_line(mut order, line)' for a 'mut' parameter, and 'mut order.add_line(line)' "
        + "for a record's 'mut fn'. Write 'mut' in front of the value the call changes.");

    public static readonly DiagnosticCodeInfo OwnedMissingAtCall = new(
        "AGNI2601",
        "'owned' missing at the call",
        "A function that takes a value over says so with 'owned', and the call says so too, as in 'archive(owned order)'. "
        + "After the call the value belongs to the function and can no longer be used here. Write 'owned' in front of "
        + "the value the call takes over.");

    public static readonly DiagnosticCodeInfo MarkerDoesNotMatch = new(
        "AGNI2602",
        "'mut' or 'owned' does not match the function",
        "'mut' and 'owned' at a call repeat what the function says about that parameter: 'mut' where the parameter is "
        + "'mut', 'owned' where it is 'owned', and nothing where it is neither. 'mut' in front of a line is only for "
        + "calling a record's 'mut fn', as in 'mut order.add_line(line)'. Remove the word, or write the one the function "
        + "asks for.");

    public static readonly DiagnosticCodeInfo NotAChangeablePlace = new(
        "AGNI2603",
        "'mut' needs a variable",
        "'mut' changes a value in place, so the caller must have a place that can change: a 'var' variable, a 'mut' or "
        + "'owned' parameter, or a field of one of these. A value worked out on the spot, such as the result of a call, "
        + "has no such place. Store it in a 'var' first and pass that.");

    public static readonly DiagnosticCodeInfo UsedAfterHandedOver = new(
        "AGNI2604",
        "Used after it was handed over",
        "A value passed with 'owned' now belongs to the function that took it, so the name can no longer be used after "
        + "that line. The message names the line where it was handed over. Use the value before handing it over, or "
        + "pass it without 'owned' if the function does not need to keep it.");

    public static readonly DiagnosticCodeInfo TwoChangesAtOnce = new(
        "AGNI2605",
        "Two changes to one value at once",
        "One call cannot be given the same value, or a value and a field of it, twice to change with 'mut' (or to change "
        + "and to take over with 'owned'), because the two changes would overlap. Pass the value once, or make two calls "
        + "one after the other.");

    public static readonly DiagnosticCodeInfo ChangedAfterFrozen = new(
        "AGNI2606",
        "Changed after 'frozen'",
        "'frozen order' gives up the right to change 'order', so it can be shared. After that line 'order' can still be "
        + "read but no longer changed. Make every change before 'frozen', or change a copy held in a new 'var'.");

    public static readonly DiagnosticCodeInfo MutFunctionOutsideRecord = new(
        "AGNI2607",
        "'mut fn' belongs inside a record",
        "'mut fn' declares a record's own function that changes the record's fields. A function outside a record has "
        + "no record of its own to change; to change a value it is given, mark that parameter 'mut' instead, as in "
        + "'fn add_line(mut order: Order, line: Line)'.");

    public static readonly DiagnosticCodeInfo FrozenWithoutEffect = new(
        "AGNI2608",
        "'frozen' has no effect here",
        "'frozen' gives up the right to change a value that could otherwise change. On a 'let' value, on a value "
        + "written on the spot such as 'frozen 5', or on a value that is already frozen, there is nothing to give up, "
        + "so the word does nothing. Remove it.");

    public static readonly DiagnosticCodeInfo AwaitMissing = new(
        "AGNI2700",
        "'await' missing at the call",
        "An 'async' function, or an 'async' binding to .NET, may pause while it waits for a file or the network. "
        + "Its call says so with 'await' in front, so a reader sees every place where the program can pause: "
        + "'let text = await read_text(path)'. Only an 'async' function can wait, so the function that makes the call "
        + "is 'async' too. Write 'await' in front of the call.");

    public static readonly DiagnosticCodeInfo AwaitOutsideAsync = new(
        "AGNI2701",
        "'await' in a function that is not async",
        "'await' pauses the function until the call it waits for is done, and only a function marked 'async' can pause. "
        + "Mark the function 'async', as in 'async fn load()' or 'async fn main()'; every call of it then needs 'await' in turn.");

    public static readonly DiagnosticCodeInfo NothingToAwait = new(
        "AGNI2702",
        "'await' on something that does not wait",
        "'await' is written only in front of a call of an 'async' function or of an 'async' binding to .NET. "
        + "Other calls and values are ready at once, so there is nothing to wait for. Remove 'await'.");

    public static readonly DiagnosticCodeInfo ForeignAsyncMismatch = new(
        "AGNI2703",
        "'async' does not match the .NET method",
        "A .NET method that gives back a Task or a ValueTask finishes later, so its binding is written 'async fn', and "
        + "the call needs 'await'. A .NET method that gives back its answer at once is bound without 'async'. Add or "
        + "remove 'async' so the binding matches the method.");

    public static readonly DiagnosticCodeInfo AsyncCannotChange = new(
        "AGNI2704",
        "An async function cannot change a value it is given",
        "An 'async' function may pause while it waits, and other code runs during the pause. A 'mut' parameter, or an "
        + "'async mut fn' that changes its record, would let the value change under that other code, so the two do not "
        + "go together, as in C#. Give the changed value back instead, or split the waiting from the change.");

    public static readonly DiagnosticCodeInfo PromiseHasSideEffect = new(
        "AGNI2800",
        "A promise uses something with a side effect",
        "A promise ('requires' or 'ensures') is checked every time the function is called, so checking it must not "
        + "change what the program does. It can only call functions that have no side effects: no 'print', no .NET "
        + "call through 'foreign', and no function that does either of these, however deep. It cannot change or take "
        + "over a value with 'mut' or 'owned' either. Work the value out without the side effect, or move that part "
        + "into the function's body.");

    public static readonly DiagnosticCodeInfo ResultOutsideEnsures = new(
        "AGNI2801",
        "'result' outside 'ensures'",
        "'result' names the value a function gives back, so it exists only in an 'ensures' line of a function that "
        + "gives back a value: 'ensures result >= 0'. It cannot be used in a 'requires' line (the function has not run "
        + "yet), inside 'old(...)', in the function's body, or in a function that gives nothing back.");

    public static readonly DiagnosticCodeInfo OldOutsideEnsures = new(
        "AGNI2802",
        "'old(...)' outside 'ensures'",
        "'old(x)' is the value 'x' had when the function was called, so it can be compared with the value at the end: "
        + "'ensures count == old(count) + 1'. It exists only in an 'ensures' line, and an 'old(...)' cannot hold "
        + "another 'old(...)' or 'result'.");

    public static readonly DiagnosticCodeInfo PromiseLeaves = new(
        "AGNI2803",
        "A promise cannot leave the function",
        "A promise is a condition that is either true or false; it cannot make the function give back a value. "
        + "'return' and '?' (which gives a failure or an absent value back to the caller) are not allowed inside "
        + "'requires' or 'ensures'. Use 'match' to look inside a value that may be absent or a failure.");

    public static readonly DiagnosticCodeInfo RequiresOnMain = new(
        "AGNI2804",
        "'main' cannot have a 'requires' line",
        "A 'requires' line is a promise the caller keeps, and a broken one names the caller. No Agni code calls 'main', "
        + "so there is no one to blame. Check the condition at the start of 'main' with 'assert' instead.");

    public static readonly DiagnosticCodeInfo RequiresAfterEnsures = new(
        "AGNI2805",
        "'requires' after 'ensures'",
        "A function's 'requires' lines say what the caller promises, and its 'ensures' lines what the function promises "
        + "back. All 'requires' lines come first, then all 'ensures' lines, so a reader finds them in the same order "
        + "everywhere. Move the 'requires' line up.");

    public static readonly DiagnosticCodeInfo PromiseOnBinding = new(
        "AGNI2806",
        "A binding to .NET has no promises",
        "Agni trusts no promise across the boundary to .NET, so a 'foreign' line cannot carry 'requires', "
        + "'ensures' or 'decreases'. Write an Agni function that calls the binding and put the promises on that function.");

    public static readonly DiagnosticCodeInfo CollectionTypeNotKnown = new(
        "AGNI2900",
        "Kind of items not known",
        "An empty list [] or an empty map [:] says nothing about what it will hold, so Agni needs the type written "
        + "where the value is kept, as in 'var names: List<Text> = []' or 'var prices: Map<Text, Int> = [:]'.");

    public static readonly DiagnosticCodeInfo ExpandingGenericData = new(
        "AGNI3515",
        "Recursive type arguments grow without end",
        "Pass the type parameter unchanged along a recursive reference.");

    public static readonly DiagnosticCodeInfo GenericDataArguments = new(
        "AGNI3514",
        "Missing or wrong type arguments",
        "A generic record or choice needs one type argument for each type parameter. Write the types between '<' and '>'.");

    public static readonly DiagnosticCodeInfo TypeArgumentsShape = new(
        "AGNI2901",
        "Wrong types in < >",
        "A list is written List<Item>, with one type in < >, and a map Map<Key, Value>, with two. Other types, such as "
        + "Int, a record or a type parameter like T, take nothing in < >. Write the type with the right number of types.");

    public static readonly DiagnosticCodeInfo TypeParameterNotKnown = new(
        "AGNI2902",
        "Type parameter not known at the call",
        "A generic function such as 'fn first<T>(xs: List<T>) -> T?' learns what T is from the arguments of each call. "
        + "Here no argument tells what one of its type parameters is. Give an argument whose type names it, for example "
        + "a list with a written type: 'let empty: List<Int> = []' and then 'first(empty)'.");

    public static readonly DiagnosticCodeInfo CollectionCopied = new(
        "AGNI2903",
        "This line may copy a list or map",
        "A note, not an error. Lists and maps behave as values: a copy never sees later changes to the original. Agni "
        + "shares one list or map between two holders and keeps them apart when one of them changes it. For that it may "
        + "copy the list or map once, not at every change. This line changes one that was shared before. It matters only "
        + "for very large ones: then change it before sharing it, or hand it over with 'owned'. Lists, sets and maps kept "
        + "in a record need no care and give no note.");

    public static readonly DiagnosticCodeInfo CannotLoopOver = new(
        "AGNI2904",
        "A 'for' loop cannot go through this",
        "A 'for' loop goes through a range of whole numbers ('for i in 0..10'), the items of a list in order "
        + "('for item in items') or the items of a set. Loop over one of those.");

    public static readonly DiagnosticCodeInfo FunctionValueReachesOut = new(
        "AGNI2905",
        "An inline function reaches a value that can change",
        "An inline function, such as 'fn(x: Int) -> Int { x * 2 }', may read the frozen values around it ('let' values, "
        + "parameters and loop values) but never a 'var', a 'mut' or 'owned' parameter, and it never changes anything "
        + "outside itself. Copy what it needs into a 'let' first, or pass it in as an argument.");

    public static readonly DiagnosticCodeInfo FunctionValueTypeNotKnown = new(
        "AGNI2906",
        "Type of a function value not known",
        "A generic function such as 'fn first<T>(xs: List<T>) -> T?' passed by its name needs to know what T is. Use it "
        + "where a function type is written, for example as the argument for a parameter 'f: fn(List<Int>) -> Int?', or "
        + "write a small inline function that calls it.");

    public static readonly DiagnosticCodeInfo UncheckedConversion = new(
        "AGNI3000",
        "Outside data used as a range type without a check",
        "A value that comes straight from outside the program, here from a .NET method bound with 'foreign', "
        + "cannot become a range type such as 'Quantity' by itself, because nothing outside Agni keeps its rule. "
        + "Convert it with the type's checked conversion, 'Quantity.from(n)', which gives a Result: Ok with the value "
        + "when it keeps the rule, Err with a message when it does not. Then handle the Err like any other failure.");

    public static readonly DiagnosticCodeInfo ForeignGivesRangeType = new(
        "AGNI3001",
        "A binding cannot give back a range type",
        "A .NET method knows nothing about the rule of an Agni range type, so a 'foreign' line cannot promise that "
        + "its result keeps one. Bind the method with the plain type (Int, Float, Text or Byte) and convert the "
        + "result where it enters the program with the type's checked conversion, 'Quantity.from(n)'.");

    public static readonly DiagnosticCodeInfo RangeTypeCalled = new(
        "AGNI3002",
        "A range type is not called like a record",
        "A range type such as 'type Quantity = Int where value >= 1' has no fields, so 'Quantity(5)' does not make "
        + "one. Inside the program a plain value is given where the range type is wanted, and its rule is checked "
        + "there: 'let q: Quantity = 5'. Where the value may break the rule and the program must handle that, use "
        + "the checked conversion 'Quantity.from(n)', which gives a Result.");

    public static readonly DiagnosticCodeInfo RangeTypeFunctionUnknown = new(
        "AGNI3003",
        "Unknown function of a range type",
        "A range type has exactly one function of its own, the checked conversion 'from': 'Quantity.from(n)' gives "
        + "Ok(n) when n keeps the rule and Err with a message when it does not.");

    public static readonly DiagnosticCodeInfo WrittenValueBreaksRule = new(
        "AGNI3004",
        "A written value breaks the rule of a range type",
        "A value written directly in the code, such as the 0 in 'let q: Quantity = 0', is checked against the rule "
        + "of the range type before the program runs, and this one does not keep it. Write a value that keeps the "
        + "rule. Where the value comes from outside or may break the rule, use the checked conversion "
        + "'Quantity.from(n)', which gives a Result.");

    public static readonly DiagnosticCodeInfo RangeTypeWithoutRule = new(
        "AGNI3005",
        "A range type needs a rule",
        "A 'type' line gives a new type a rule: 'type Quantity = Int where value >= 1'. Without 'where' it would "
        + "only be a second name for an existing type, which adds no safety, so Agni does not have it. Add a "
        + "'where' rule, or use the existing type.");

    public static readonly DiagnosticCodeInfo RangeRuleCallMayStop = new(
        "AGNI3009",
        "A range rule calls a function that could stop the program",
        "Use simple crash-free helpers, guard arithmetic, and remove loops and recursive calls.");

    public static readonly DiagnosticCodeInfo RangeRuleNeverHolds = new(
        "AGNI3010",
        "A range rule that no value meets",
        "The rule after 'where' says which values a range type holds. Agni found that no value can meet this rule, as in "
        + "'value > 5 and value < 3': together its parts, and the rules of the types it is built on, rule out every value. "
        + "Such a type could never hold a value, and every promise about one would count as proved while saying nothing. "
        + "Correct the rule so that the values meant really meet it, for example 'value >= 3 and value <= 5'.");

    public static readonly DiagnosticCodeInfo RangeRuleMayStop = new(
        "AGNI3008",
        "A range rule that could stop the program",
        "Guard arithmetic with earlier comparisons in the same and chain so it cannot overflow or divide by zero.");

    public static readonly DiagnosticCodeInfo RangeRuleLoops = new(
        "AGNI3006",
        "The rule of a range type needs the range type itself",
        "Every value given to a range type is checked with its rule. This rule calls a function that, directly or "
        + "through other functions, gives a value to the same range type, so checking the rule would start another "
        + "check of the rule, forever. Write the rule with plain comparisons, or have the function take the plain "
        + "type (Int, Float, Text or Byte).");

    public static readonly DiagnosticCodeInfo RangeTypesDependOnEachOther = new(
        "AGNI3007",
        "Range types are defined in terms of each other",
        "A range type can be defined over another range type, as in 'type SmallQty = Quantity where value <= 10', "
        + "but the chain has to end in Int, Float, Text or Byte. Here the types refer to each other in a circle. "
        + "Base one of them on a plain type.");

    public static readonly DiagnosticCodeInfo PromiseChangedSinceApproval = new(
        "AGNI3040",
        "Promise changed since it was approved",
        "A person approved the promises of this file, and the approved sheet is kept in the baseline file next to it "
        + "(name.baseline.json). This promise no longer reads as approved. A changed 'requires' can ask more of every "
        + "caller, and a changed 'ensures' can guarantee less, so no tool or AI agent may change a promise on its own. "
        + "The same code is used when a public function can now touch more than was approved, for example when it starts to change the database. "
        + "Put the approved promise back, or ask a person to review the new one and approve it by saving the new sheet "
        + "('agni contracts name.agni --json', written to name.baseline.json) in a reviewed commit.");

    public static readonly DiagnosticCodeInfo PromiseNotApproved = new(
        "AGNI3041",
        "New promise not yet approved",
        "This file has a baseline of approved promises (name.baseline.json), and this promise is not in it. Every "
        + "promise is approved by a person before it counts. Ask a person to review it and approve it by saving the "
        + "new sheet ('agni contracts name.agni --json', written to name.baseline.json) in a reviewed commit.");

    public static readonly DiagnosticCodeInfo PromiseRemovedSinceApproval = new(
        "AGNI3042",
        "Approved promise removed",
        "A promise that a person approved is no longer in the file. Removing an 'ensures' guarantees less to every "
        + "caller, so it needs the same approval as any change. Put the promise back, or ask a person to approve its "
        + "removal by saving the new sheet ('agni contracts name.agni --json', written to name.baseline.json) in a "
        + "reviewed commit.");

    public static readonly DiagnosticCodeInfo VerdictLowered = new(
        "AGNI3043",
        "Verdict lower than approved",
        "Each promise ends with a verdict: Proved (true for every input), Bounded (true up to a stated size), Tested "
        + "(no failure found in generated inputs) or Guarded (checked every time the program runs). The baseline "
        + "records the verdict a person approved, and this promise now has a lower one. Only a person may accept a "
        + "lower verdict. Make the promise reach its approved verdict again, or ask a person to approve the lower one.");

    public static readonly DiagnosticCodeInfo ForeignNotApproved = new(
        "AGNI3044",
        ".NET binding not yet approved",
        "A 'foreign' binding calls .NET code that Agni takes on trust: nothing it does is checked or proved. Each "
        + "binding is approved by a person, and this one is not in the baseline (name.baseline.json). Ask a person to "
        + "review it and approve it by saving the new sheet ('agni contracts name.agni --json', written to "
        + "name.baseline.json) in a reviewed commit, or remove the binding.");

    public static readonly DiagnosticCodeInfo AssumptionCountRaised = new(
        "AGNI3045",
        "More taken on trust than approved",
        "The assumption count is how many things a file takes on trust instead of checking them; each .NET "
        + "binding, each proof hole (?) and each accepted lower verdict counts as one. The baseline (name.baseline.json) records the count a person approved, and the file "
        + "now takes more on trust. Remove what was added, or ask a person to approve the higher count by saving the "
        + "new sheet in a reviewed commit.");

    public static readonly DiagnosticCodeInfo BaselineUnreadable = new(
        "AGNI3046",
        "Baseline file cannot be used",
        "The baseline file next to this file (name.baseline.json) records the promises a person approved. It could "
        + "not be read, or what it says does not fit together, so nothing can be compared with it and the file is "
        + "refused. Ask a person to restore the baseline from the last reviewed commit, or to save a new one with "
        + "'agni contracts name.agni --json' in a reviewed commit.");

    public static readonly DiagnosticCodeInfo BaselineWithoutSource = new(
        "AGNI3047",
        "Approval file without its source",
        "Rename the approval file to match the renamed source, or remove it if the source is gone.");

    public static readonly DiagnosticCodeInfo ExampleRejected = new(
        "AGNI3048",
        "Rejected example waits for review",
        "Answer yes if the result is correct. If the result is wrong, fix it and approve the file again.");

    public static readonly DiagnosticCodeInfo JsonNamesNotApproved = new(
        "AGNI3049",
        "JSON names differ from the approved ones",
        "The approval file records the names that the public records and choices of this file have in JSON. Other programs "
        + "send and read those names, so changing one can break them. This is a warning: the program still builds and runs. "
        + "Put the approved names back, or ask a person to approve the file again with 'agni contracts name.agni --approve'.");

    public static readonly DiagnosticCodeInfo IntentLineMissing = new(
        "AGNI3080",
        "Public function without an intent line",
        "Every public function ('pub fn') carries one plain sentence saying what it is for, written as a comment on "
        + "the line directly above it, for example a line reading 'Works out the total price in cents.' after the two "
        + "slashes that start a comment. A person reviewing the promises reads this line first, and later checks "
        + "compare the promise with it. Write the sentence yourself: no tool can know what the function is for. A "
        + "blank line between the comment and the function means the comment is not the intent line.");

    public static readonly DiagnosticCodeInfo ExampleChanged = new(
        "AGNI3081",
        "Example changed since it was shown",
        "An answer given with --answer names an example by its id, such as 'total-1-a3f9'. The last four characters are a "
        + "fingerprint of the case: its inputs and the result the code gives. The code or the promise changed after the "
        + "examples were shown, so this example is no longer the one the person saw, and the answer is not used. Run "
        + "'agni contracts name.agni --examples' again, show the person the new examples, and answer with their new ids.");

    public static readonly DiagnosticCodeInfo ImportantNeedsTwoApprovals = new(
        "AGNI3100",
        "Important function needs two approvals",
        "Important functions need two different names recorded with --approve --by <name>. Names are a record; the reviewed commit remains the real approval.");

    public static readonly DiagnosticCodeInfo OpenReReviewFlags = new(
        "AGNI3103",
        "Open re-review flags",
        "Use --clear <function> after re-reading each flagged function before approving.");

    public static readonly DiagnosticCodeInfo ApprovalNameRequired = new(
        "AGNI3102",
        "Approval name required",
        "Use --approve --by <name> for important functions. Names must be nonempty, at most 100 characters, and contain no control characters.");

    public static readonly DiagnosticCodeInfo ImportantFunctionUnknown = new(
        "AGNI3101",
        "Important function not found",
        "The baseline file (name.baseline.json) lists a function as important, but the file has no function of that "
        + "name. It may have been renamed or removed, and then its extra protection would be lost without anyone "
        + "noticing. Ask a person to put the function back or to update the list of important functions in a reviewed "
        + "commit.");

    public static readonly DiagnosticCodeInfo QuantifierOutsidePromise = new(
        "AGNI3140",
        "'forall' or 'exists' outside a promise",
        "'forall v in values: v <= best' and 'exists v in values: v == best' say something about every item, or about "
        + "some item, of a list, a set or a range 'a..b'. They are written only in promises: a 'requires', 'ensures' or "
        + "loop 'invariant' line. In the body of a function, go through the items with a 'for' loop instead.");

    public static readonly DiagnosticCodeInfo QuantifierSource = new(
        "AGNI3141",
        "'forall' or 'exists' over something that has no items",
        "After 'in' comes what the items are taken from: a list, a set, a part of a list such as 'values[0..i]', or a "
        + "range of whole numbers 'a..b' (from a up to, not including, b). This value is none of these.");

    public static readonly DiagnosticCodeInfo DecreasesTwice = new(
        "AGNI3142",
        "More than one 'decreases' line",
        "A 'decreases' line names one whole number that gets smaller every time round a loop, or at every call of a "
        + "function to itself, and never goes below 0. A loop or a function has at most one such line. Keep the one "
        + "that shrinks and remove the others.");

    public static readonly DiagnosticCodeInfo DecreasesOnFor = new(
        "AGNI3143",
        "'decreases' on a 'for' loop",
        "A 'for' loop goes through a fixed range or a fixed list once, so it always finishes and needs no 'decreases' "
        + "line. Remove the line. 'decreases' belongs on a 'while' loop, or on a function that calls itself.");

    public static readonly DiagnosticCodeInfo LoopValueInInvariant = new(
        "AGNI3144",
        "The item of a 'for' loop used in its 'invariant'",
        "An 'invariant' must be true before the loop takes its first item, when the loop value of 'for x in items' "
        + "has no value yet, so it cannot name that value. Say what is true of the items in another way, or loop over "
        + "a range of positions ('for i in 0..items.length'), whose number the invariant may use.");

    public static readonly DiagnosticCodeInfo LemmaCallPlace = new(
        "AGNI3180",
        "A lemma is called as a step of its own",
        "A lemma is a proved fact, not a function: it gives back nothing and never runs. Call it on a line of its own, "
        + "as in 'sum_formula(n - 1)', inside a function or another lemma; from that line on, its 'ensures' is known for "
        + "those values. It cannot be used as a value, inside a promise or a range rule, or passed as a function value.");

    public static readonly DiagnosticCodeInfo LemmaBodyStep = new(
        "AGNI3181",
        "A lemma holds proof steps only",
        "The body of a lemma is a proof, which never runs. It may hold 'let' values, 'if' and 'match' to split cases, "
        + "'assert', 'calc' chains, '??' holes and calls of lemmas. Changing a 'var', loops and calls that do something, "
        + "such as print, belong in a function.");

    public static readonly DiagnosticCodeInfo LemmaHeader = new(
        "AGNI3182",
        "A lemma header like a function's",
        "A lemma is written 'lemma name(n: Int) requires ... ensures ... { ... }'. It gives back nothing, so it has no "
        + "'-> Type'; it is proof-only, so it is not 'pub' or 'async', has no type parameters and no 'mut' or 'owned' "
        + "parameters. Remove the part that is not allowed.");

    public static readonly DiagnosticCodeInfo CalcStep = new(
        "AGNI3183",
        "A 'calc' chain that cannot be read",
        "A 'calc' chain lists whole-number values joined by '==', '<', '<=', '>' or '>=', as in "
        + "'calc { (a + b) * 2 == a * 2 + b * 2 == 2 * a + 2 * b }'. Each step is proved on its own, and the first value "
        + "compared with the last becomes known. Going up ('<', '<=') and down ('>', '>=') cannot be mixed in one chain, "
        + "and '!=' is not a step.");

    public static readonly DiagnosticCodeInfo ProofHole = new(
        "AGNI3184",
        "A proof hole",
        "'??' marks a place where a proof is not finished. The message shows what is still to be proved there (the goal) "
        + "and what is known at that point. A function or lemma with a hole is never Proved; replace the hole with the "
        + "missing steps, such as a lemma call, an 'assert' or a 'calc' chain.");

    public static readonly DiagnosticCodeInfo HoleSpelling = new(
        "AGNI3185",
        "A proof hole is written '??'",
        "A single '?' passes a missing value or a failure on to the caller. A proof hole, which shows the goal at that "
        + "point, is written with two question marks: '??'.");

    public static readonly DiagnosticCodeInfo ProofFileContent = new(
        "AGNI3186",
        "Something that runs, in a proof file",
        "A file whose name ends in '.proof.agni' holds proof-only code: lemmas, and the functions and types they talk "
        + "about. It never runs, so it has no 'main', no 'test' blocks and no 'foreign' lines. Move those to an ordinary "
        + ".agni file.");

    public static readonly DiagnosticCodeInfo DependsOnProofFile = new(
        "AGNI3187",
        "Ordinary code depends on a proof file",
        "Code that runs and carries promises cannot depend on a '.proof.agni' file, so proofs can be changed or removed "
        + "without changing what the program does. A proof file may use ordinary files, never the other way round. "
        + "Move the lemma this file needs into it, or remove the 'use' line.");

    public static readonly DiagnosticCodeInfo ShiftCountOutOfRange = new(
        "AGNI3240",
        "Shift amount outside 0 to 63",
        "An Int has 64 bits, so '<<' and '>>' move them by 0 to 63 places. A shift by a written number outside that "
        + "range would always stop the program when it runs, so it is refused before it runs. Use a number from 0 to "
        + "63. To clear an Int, write 0; to keep only the sign of x, write 'x >> 63'. Inside a promise or a lemma, "
        + "'x << k' is maths and k may be larger.");

    public static readonly DiagnosticCodeInfo EditTargetNotFound = new(
        "AGNI3380",
        "Nothing to edit by that name",
        "'agni edit' finds what to change by name: a function or lemma, a loop by its number counted from 1, a line by "
        + "its number or its exact text, a local name, or the item to insert after. Nothing in the file has the name or "
        + "number the instruction gave. The message lists what is there; fix the instruction and run it again. The file "
        + "was not changed.");

    public static readonly DiagnosticCodeInfo EditTargetAmbiguous = new(
        "AGNI3381",
        "More than one place fits the edit",
        "The instruction names something that appears more than once, so 'agni edit' cannot tell which one is meant. "
        + "Choose a line by its number instead of its text, or rename one of the two things first. The file was not "
        + "changed.");

    public static readonly DiagnosticCodeInfo EditTextDoesNotFit = new(
        "AGNI3382",
        "The edit's text does not fit there",
        "The text the instruction gave cannot go where it was asked to go: a line must start with the right word "
        + "('requires', 'ensures' or 'decreases' on a function, 'invariant' or 'decreases' on a loop), a body must be one "
        + "'{ ... }' block, an inserted item must be exactly one function or lemma with a new name, a new local name must "
        + "be free, and the edited file must still parse. The file was not changed.");

    public static readonly DiagnosticCodeInfo EditWouldAddErrors = new(
        "AGNI3383",
        "The edit would add errors",
        "After the edit, 'agni check' would still report errors, or would report new ones, so the edit was refused and "
        + "the file was not changed. The message lists the errors. Change the instruction, or first add what it "
        + "needs (for example a helper function it calls).");

    public static readonly DiagnosticCodeInfo EditFileDoesNotParse = new(
        "AGNI3384",
        "The file must parse before it is edited",
        "'agni edit' works on the structure of the file, so it needs a file without syntax errors. Fix the syntax errors "
        + "that 'agni check' reports first. The file was not changed.");

    public static readonly DiagnosticCodeInfo EditLockedPromiseWithErrors = new(
        "AGNI3385",
        "A locked promise cannot be edited while the file has errors",
        "The file's promises are locked by its baseline file, and the approval lock can only compare promises once the "
        + "file has no errors. Until then, 'agni edit' refuses instructions that add, change or remove a 'requires' or "
        + "'ensures' line. Fix the errors first; a person approves promise changes with 'agni contracts --approve'. The "
        + "file was not changed.");

    public static readonly DiagnosticCodeInfo ParallelWithoutAwait = new(
        "AGNI3420",
        "'parallel' is written after 'await'",
        "A 'parallel' block starts its items at once and then waits for all of them, so it is always written right "
        + "after 'await', as in 'let (a, b) = await parallel { total(xs), count(xs) }'. Like every 'await', it can be "
        + "used only inside an 'async' function or a test. Write 'await' in front of 'parallel'.");

    public static readonly DiagnosticCodeInfo ParallelNeedsTwoItems = new(
        "AGNI3421",
        "A 'parallel' block needs two or more items",
        "A 'parallel' block runs its items at the same time, so it holds two or more expressions separated by commas. "
        + "With a single item there is nothing to run alongside it: call it directly instead.");

    public static readonly DiagnosticCodeInfo WaitingInsideTask = new(
        "AGNI3422",
        "No waiting inside an item of a 'parallel' block",
        "Each item of a 'parallel' block is a task of its own, and the block already waits for every item. An item that "
        + "calls an 'async' function is written without 'await', as in 'await parallel { load(a), load(b) }'. 'await' "
        + "anywhere inside an item, and a call of an 'async' function that is only a part of an item, are refused: make "
        + "that call an item of its own, or wait for it before the block.");

    public static readonly DiagnosticCodeInfo LeavingInsideTask = new(
        "AGNI3423",
        "No leaving early from inside an item of a 'parallel' block",
        "Each item of a 'parallel' block is a task of its own, and every item must give its result to the block. '?', "
        + "'return', and a 'break' or 'continue' of a loop outside the item would leave the function or the loop from "
        + "inside a task, so they are refused there. Take the results apart after the block and use '?' on them there.");

    public static readonly DiagnosticCodeInfo TaskReadsVar = new(
        "AGNI3424",
        "A task may not read a 'var'",
        "A task may only use frozen values or values handed over with 'owned'. A 'var' of the function around the block "
        + "can change, so an item may not read it. Copy it into a 'let' before the block, as in 'let snapshot = total', "
        + "and use the copy in the item; or write 'frozen total' in the item.");

    public static readonly DiagnosticCodeInfo TasksShareChangeable = new(
        "AGNI3425",
        "Two tasks could change the same value",
        "Items of a 'parallel' block run at the same time, so none of them may change a value that belongs to the "
        + "function around the block: no 'mut' argument, no assignment, no 'mut' call, and no use of an 'owned' or "
        + "'mut' parameter of that function. Anything shared and changeable between tasks belongs in a keeper.");

    public static readonly DiagnosticCodeInfo OwnedInTwoTasks = new(
        "AGNI3426",
        "A value handed over to one task is used by another",
        "'owned x' in an item of a 'parallel' block hands 'x' to that task alone. No other item of the same block may "
        + "use 'x', and after the block 'x' can no longer be used. Hand it to one item only, or pass a copy.");

    public static readonly DiagnosticCodeInfo ParallelResultsNotTakenApart = new(
        "AGNI3427",
        "The results of a 'parallel' block are taken apart with 'let (...)'",
        "A 'parallel' block whose items give values gives one result per item. They are named in written order with "
        + "'let (a, b) = await parallel { f(), g() }', using '_' for a result that is not needed. The block cannot be "
        + "used as one value anywhere else.");

    public static readonly DiagnosticCodeInfo LetPatternOnlyForParallel = new(
        "AGNI3428",
        "'let (...)' takes apart only a 'parallel' block",
        "'let (a, b) = ...' names the results of 'await parallel { ... }', one name or '_' per item. Other values cannot be "
        + "taken apart this way; use 'let' with a single name.");

    public static readonly DiagnosticCodeInfo LetPatternCountMismatch = new(
        "AGNI3429",
        "One name per item of the 'parallel' block",
        "'let (a, b) = await parallel { ... }' needs exactly one name or '_' for each item of the block, in the same order. "
        + "Add or remove names so the counts match; write '_' for a result that is not needed.");

    public static readonly DiagnosticCodeInfo KeeperReachedOutsideWith = new(
        "AGNI3400",
        "A keeper's contents are reached only inside 'with'",
        "A keeper holds values that can change and may be shared by several parts of a program, so its fields and its "
        + "functions are reached only inside 'with stock { ... }', which lets one visitor in at a time. Outside a 'with' "
        + "block that names the keeper, reading a field or calling one of its functions is refused. Put the line inside "
        + "'with', naming the 'let' value or parameter that holds the keeper. An inline function inside 'with' cannot "
        + "reach the keeper either, because it could run after the visit has ended.");

    public static readonly DiagnosticCodeInfo WithTargetNotAllowed = new(
        "AGNI3401",
        "'with' names keeper values by their plain names",
        "'with' names one or more keepers to visit. Each one is a 'let' value or a parameter whose type is a keeper, "
        + "written by its plain name. A field path such as 'order.stock', a call, a 'var', a loop's value, or a 'mut' or "
        + "'owned' parameter cannot be named. To visit a keeper kept somewhere else, first write 'let stock = "
        + "order.stock', then 'with stock { ... }'.");

    public static readonly DiagnosticCodeInfo WithTargetTwice = new(
        "AGNI3402",
        "The same keeper is named twice in 'with'",
        "Each keeper is named once in a 'with' line; naming it twice adds nothing. Remove the second one.");

    public static readonly DiagnosticCodeInfo WaitingInsideVisit = new(
        "AGNI3403",
        "No waiting inside a visit",
        "While a 'with' block runs, no one else can visit the keepers it names. Waiting there with 'await', starting "
        + "'parallel' work or pausing with 'yield' would keep everyone else out for as long as the wait lasts, and could "
        + "leave two parts of the program waiting for each other for ever. Move the 'await' after the 'with' block and "
        + "pass what it needs in a 'let' value. A keeper's own functions run inside a visit, so they cannot be 'async'.");

    public static readonly DiagnosticCodeInfo NestedVisit = new(
        "AGNI3404",
        "A visit cannot contain another visit",
        "Inside a 'with' block, and inside a keeper's own functions, another 'with' block is refused, and so is a call to "
        + "a function that visits a keeper, directly or through other calls. Two visits inside each other could leave two "
        + "parts of the program each waiting for the other's keeper. To use several keepers at once, name them all in "
        + "one 'with' line: 'with from, to { ... }'.");

    public static readonly DiagnosticCodeInfo KeeperInPromise = new(
        "AGNI3405",
        "A promise cannot read a keeper",
        "A promise ('requires', 'ensures' or a loop's 'invariant') is a condition that must not change what the program "
        + "does. Reading a keeper needs a visit, which is a side effect, so a promise cannot read a keeper's fields, call "
        + "its functions or contain a 'with' block. Keep the value in a 'let' inside the function and check it with "
        + "'assert'. A keeper's own 'invariant' lines are the exception: they read its fields by name.");

    public static readonly DiagnosticCodeInfo VisitInFunctionValue = new(
        "AGNI3406",
        "A function value cannot visit a keeper",
        "An inline function value cannot contain a 'with' block, and a named function that visits a keeper, directly or "
        + "through other calls, cannot be passed as a value. A function value can be called from anywhere, even inside "
        + "another visit, so visiting from it could make two parts of the program wait for each other. Call the function "
        + "directly instead.");

    public static readonly DiagnosticCodeInfo KeeperComparedOrPrinted = new(
        "AGNI3407",
        "A keeper cannot be compared or printed",
        "A keeper is a handle to values that can change, so '==' and '!=' cannot compare it, it cannot be inserted into a "
        + "text or printed, and a list of keepers has no '.contains()'. This also holds for a record, list or other value "
        + "that holds a keeper. Inside 'with', compare or print the keeper's fields instead.");

    public static readonly DiagnosticCodeInfo KeeperAssignedWhole = new(
        "AGNI3408",
        "A keeper is not replaced as a whole",
        "A value that holds a keeper always holds the same keeper: a 'var', a field or a parameter of a keeper type is not "
        + "given a new keeper with '='. Change the keeper's fields inside 'with' instead, or keep the new keeper in a new "
        + "'let' value.");

    public static readonly DiagnosticCodeInfo ApprovalQualityRequired = new(
        "AGNI3440",
        "Current specification quality record required",
        "Before approving an important function, run the specification checks and obtain a second opinion for its current promise.");

    public static readonly DiagnosticCodeInfo ApprovalFindingsUnseen = new(
        "AGNI3441",
        "Finding acknowledgement required",
        "Use --approve --by <name> --seen <finding id> to mark an open finding. Two different approvers must each mark every finding of an important function.");

    public static readonly DiagnosticCodeInfo ExplainSubjectMalformed = new(
        "AGNI3450",
        "Subject of 'agni explain' cannot be read",
        "'agni explain' takes one goal subject: an .agni file and a line number from 1 up, written 'file.agni:12', or "
        + "an .agni file and the stable id from 'agni verify --json', written 'file.agni:total'. Check the file name "
        + "and the line number or id.");

    public static readonly DiagnosticCodeInfo ExplainTargetNotFound = new(
        "AGNI3451",
        "Nothing to explain at that line or id",
        "'agni explain' found no promise, loop line, assert, proof step or arithmetic check at the line or id that was "
        + "given. The message lists the ids on the nearest lines in the file; run 'agni verify file.agni --json' to see "
        + "every goal and its line.");

    public static readonly DiagnosticCodeInfo InterfaceMemberMissing = new(
        "AGNI3500",
        "Missing interface function",
        "Add the function named in the interface with the same header.");

    public static readonly DiagnosticCodeInfo InterfaceSignatureMismatch = new(
        "AGNI3501",
        "Interface function header differs",
        "Match the interface header and update the implementation.");

    public static readonly DiagnosticCodeInfo InterfaceImplementationRequires = new(
        "AGNI3502",
        "Interface implementation adds a requirement",
        "Remove the requires line from the implementation.");

    public static readonly DiagnosticCodeInfo ProvidedTypeIsNotInterface = new(
        "AGNI3503",
        "Provided name is not a local interface",
        "List an interface declared in this file.");

    public static readonly DiagnosticCodeInfo InterfaceProvidedTwice = new(
        "AGNI3504",
        "Interface provided twice",
        "Remove the repeated interface name.");

    public static readonly DiagnosticCodeInfo TypeParameterNeedsLimit = new(
        "AGNI3505",
        "Type parameter needs a limit",
        "Add the required limit to the type parameter, or change the operation.");

    public static readonly DiagnosticCodeInfo TypeArgumentLacksLimit = new(
        "AGNI3506",
        "Type argument does not provide its limit",
        "Use a type argument that provides the required limit.");

    public static readonly DiagnosticCodeInfo InvalidTypeLimit = new(
        "AGNI3507",
        "Invalid type parameter limit",
        "Use an interface declared in this file, Ordered, or Equal.");

    public static readonly DiagnosticCodeInfo InterfaceMemberExpected = new(
        "AGNI3510",
        "Expected an interface member",
        "An interface contains function headers starting with 'fn' or 'mut fn', with optional 'requires' and 'ensures' conditions.");

    public static readonly DiagnosticCodeInfo InterfaceMemberBody = new(
        "AGNI3511",
        "An interface member has no body",
        "Keep the function header and its promises in the interface. Put the body in a record that provides the interface.");

    public static readonly DiagnosticCodeInfo InterfaceHeader = new(
        "AGNI3512",
        "Unexpected text after an interface name",
        "Write the interface body directly after the name. Interfaces have no type parameters or list of other interfaces.");

    public static readonly DiagnosticCodeInfo ProvidedInterfaceName = new(
        "AGNI3513",
        "Expected the name of an interface",
        "Write the interface name by itself in the record's list, as in 'record Circle: Shape'.");

    public static readonly DiagnosticCodeInfo YieldOutsideSequence = new(
        "AGNI3520",
        "Yield outside a sequence function",
        "Use 'yield' inside a function returning Seq, or use an ordinary return.");

    public static readonly DiagnosticCodeInfo SequenceMissingYield = new(
        "AGNI3521",
        "Sequence function has no yield",
        "Add a 'yield' statement, or return a List.");

    public static readonly DiagnosticCodeInfo SequenceReturnValue = new(
        "AGNI3522",
        "Sequence function returns a value",
        "Use 'yield' to give an item or a bare 'return' to end the sequence.");

    public static readonly DiagnosticCodeInfo SequenceWaiting = new(
        "AGNI3523",
        "Waiting inside a sequence",
        "Waiting inside a sequence is not available. Wait before calling the sequence function.");

    public static readonly DiagnosticCodeInfo SequenceParameter = new(
        "AGNI3524",
        "Sequence function has a mut or owned parameter",
        "Use a parameter without a 'mut' or 'owned' marker.");

    public static readonly DiagnosticCodeInfo SequenceEnsures = new(
        "AGNI3525",
        "Sequence function has an ensures line",
        "Remove the 'ensures' line. A sequence function may have 'requires' lines.");

    public static readonly DiagnosticCodeInfo SequenceComparison = new(
        "AGNI3526",
        "Sequence compared for equality",
        "Make lists from finite sequences before comparing their items.");

    public static readonly DiagnosticCodeInfo SequencePrinting = new(
        "AGNI3527",
        "Sequence printed as text",
        "Print the items in a loop or make a list from a finite sequence before printing.");

    public static readonly DiagnosticCodeInfo SequenceQuantifier = new(
        "AGNI3528",
        "Quantifier over a sequence",
        "Use a list, a set or a range in 'forall' and 'exists'.");

    public static readonly DiagnosticCodeInfo SequenceYieldType = new(
        "AGNI3529",
        "Yielded value has the wrong type",
        "Yield a value of the item type written in Seq.");

    public static readonly DiagnosticCodeInfo SequenceLoopDecreases = new(
        "AGNI3530",
        "Sequence loop has a decreases line",
        "Remove the 'decreases' line.");

    public static readonly DiagnosticCodeInfo SequenceLoopChange = new(
        "AGNI3531",
        "Sequence variable changed in its loop",
        "Change the variable after the loop or loop over a separate binding.");

    public static readonly DiagnosticCodeInfo SequenceTypeArguments = new(
        "AGNI3532",
        "Sequence type has invalid item types",
        "Write 'Seq' with one item type, such as 'Seq<Int>'.");

    public static readonly DiagnosticCodeInfo SequenceMethod = new(
        "AGNI3533",
        "Invalid sequence method call",
        "Use '.to_list()' with no arguments, or read the sequence with 'for'.");

    public static readonly DiagnosticCodeInfo RefiningFunctionMissing = new(
        "AGNI3540",
        "Refining function missing",
        "Provide a public function for each public function of the simple module.");

    public static readonly DiagnosticCodeInfo RefiningSignatureMismatch = new(
        "AGNI3541",
        "Refining signature differs",
        "Match the public function signature in the simple module.");

    public static readonly DiagnosticCodeInfo RefiningFunctionRequires = new(
        "AGNI3542",
        "Refining function adds a requirement",
        "Remove the requires line and inherit the simple function’s requirements.");

    public static readonly DiagnosticCodeInfo RefiningFunctionExtra = new(
        "AGNI3543",
        "Extra public refining function",
        "Remove pub from this function or provide a public counterpart in the simple module.");

    public static readonly DiagnosticCodeInfo InvalidRefinementTarget = new(
        "AGNI3544",
        "Invalid refinement target",
        "Choose an ordinary module that has no refines line of its own.");

    public static readonly DiagnosticCodeInfo InvalidRefinesLine = new(
        "AGNI3545",
        "Invalid refines line",
        "Write one refines line with a module name before all use lines and declarations.");

    public static readonly DiagnosticCodeInfo ModuleFileMissing = new(
        "AGNI3560",
        "Module file missing",
        "A use or refines line names an ordinary Agni file next to this file. Create it or correct the module name.");

    public static readonly DiagnosticCodeInfo ModuleUseCircle = new(
        "AGNI3561",
        "Module use circle",
        "Use lines cannot lead back to the same file. Remove a dependency in the circle.");

    public static readonly DiagnosticCodeInfo ModuleNameConflict = new(
        "AGNI3562",
        "Module name used by a local declaration",
        "A local declaration cannot reuse the name of a module used by its file. Choose another local name.");

    public static readonly DiagnosticCodeInfo ModuleMemberPrivate = new(
        "AGNI3563",
        "Module declaration is private",
        "Only declarations marked pub are visible across files. Make the declaration public if intended.");

    public static readonly DiagnosticCodeInfo PublicSignaturePrivateType = new(
        "AGNI3564",
        "Public signature uses a private type",
        "Every type in a public function signature must be visible to callers. Use a public type or make the function private.");

    public static readonly DiagnosticCodeInfo CrossingFunctionOrSequence = new(
        "AGNI3565",
        "Function value or sequence crosses to .NET",
        "In Agni 1.0 only plain data crosses between Agni and .NET: records, choices, lists, maps, sets, text, numbers, Byte, optional values and Result. "
        + "Keep function values and Seq inside Agni: make the declaration private, or pass a List instead of a Seq.");

    public static readonly DiagnosticCodeInfo ProjectFileLineNotUnderstood = new(
        "AGNI3600",
        "Project file line not understood",
        "Each line of agni.toml is blank, a comment starting with #, a section header such as [packages], or a setting "
        + "written as key = \"text\". Rewrite the line in one of these forms.");

    public static readonly DiagnosticCodeInfo ProjectFileUnknownKey = new(
        "AGNI3601",
        "Unknown project setting",
        "The settings of agni.toml are name, version, target and kind. Correct the spelling or remove the line.");

    public static readonly DiagnosticCodeInfo ProjectFileWrittenTwice = new(
        "AGNI3602",
        "Project setting written twice",
        "A setting, a package or a section can appear only once in agni.toml. Keep one and remove the other.");

    public static readonly DiagnosticCodeInfo ProjectFileValueNotText = new(
        "AGNI3603",
        "Project setting is not a quoted text",
        "Every value in agni.toml is one text in double quotes with nothing after it, as in version = \"1.0.0\". "
        + "Put the value in double quotes and move any comment to a line of its own.");

    public static readonly DiagnosticCodeInfo ProjectFileUnknownSection = new(
        "AGNI3604",
        "Unknown project file section",
        "The sections of agni.toml are [packages], [database] and [web]. Correct the section name or remove it.");

    public static readonly DiagnosticCodeInfo ProjectNameInvalid = new(
        "AGNI3605",
        "Project name not allowed",
        "A project name starts with an English letter and holds only English letters, digits and underscores, "
        + "at most 64 characters, as in shop or order_tools. A library made with agni new --lib also may not be named "
        + "like a word of the Agni language, such as test or use, or like a .NET library, such as System.");

    public static readonly DiagnosticCodeInfo ProjectVersionInvalid = new(
        "AGNI3606",
        "Project version not understood",
        "A project version is three whole numbers separated by dots, without leading zeros, as in 1.0.0.");

    public static readonly DiagnosticCodeInfo ProjectTargetUnsupported = new(
        "AGNI3607",
        "Project target not supported",
        "The target names the .NET version to build for, written like net11.0. Use one of the supported targets the message lists.");

    public static readonly DiagnosticCodeInfo ProjectKindInvalid = new(
        "AGNI3608",
        "Project kind not understood",
        "The kind of a project is \"program\" or \"library\". Leave the line out for a program.");

    public static readonly DiagnosticCodeInfo PackageVersionNotExact = new(
        "AGNI3609",
        "Package version not exact",
        "Each line under [packages] names one exact version, as in Humanizer = \"2.14.1\": three or four whole numbers "
        + "separated by dots, optionally followed by a label such as -beta.2. Ranges and wildcards are not allowed.");

    public static readonly DiagnosticCodeInfo LibraryNeedsName = new(
        "AGNI3620",
        "Library has no name",
        "agni.toml says kind = \"library\" but has no name line. The name is the library's file name, its package id and, "
        + "capitalised, its .NET namespace. Add a line such as name = \"shop\".");

    public static readonly DiagnosticCodeInfo LibraryPackNeedsVersion = new(
        "AGNI3621",
        "Library package has no version",
        "agni build --pack writes name.version.nupkg, so agni.toml needs a version line such as version = \"1.0.0\". Add it and build again.");

    public static readonly DiagnosticCodeInfo PackNeedsLibrary = new(
        "AGNI3622",
        "Only a library can be packed",
        "agni build --pack writes a NuGet package of a library. Write kind = \"library\" in agni.toml (with a name and a version), "
        + "or build without --pack.");

    public static readonly DiagnosticCodeInfo LibraryContractMissing = new(
        "AGNI3623",
        "Library has no Agni contract",
        "The .NET library holds no Agni.Contract.json, so it was not built by agni build from a library project, "
        + "and nothing is known about its promises. Use a library built by agni build, or bind its methods with foreign.");

    public static readonly DiagnosticCodeInfo LibraryContractUnreadable = new(
        "AGNI3624",
        "Library contract cannot be read",
        "The file is not a .NET library that can be read, or the Agni contract inside it is damaged. "
        + "The message names the problem; build the library again with agni build.");

    public static readonly DiagnosticCodeInfo LibraryContractNewer = new(
        "AGNI3625",
        "Library contract is newer than this Agni",
        "The library was built by a newer Agni whose contract format this Agni does not read. Update Agni to use this library.");

    public static readonly DiagnosticCodeInfo LibraryPackageUnreadable = new(
        "AGNI3626",
        "Library package cannot be read",
        "The file is not a NuGet package written by agni build --pack: it is not a zip file, or its .nuspec, its library "
        + "or its Agni sources are missing or damaged. The message names the problem; pack the library again.");

    public static readonly DiagnosticCodeInfo BuildFailed = new(
        "AGNI3619",
        "Build failed",
        "Agni could not build the project. Correct the problem reported in the build message.");

    public static readonly DiagnosticCodeInfo LibraryImportInvalid = new(
        "AGNI3627",
        "Library contract cannot be imported",
        "The declaration, package alias or DLL entry cannot be used by the caller. Check the reported library contract.");

    public static readonly DiagnosticCodeInfo LibraryVerdictChanged = new(
        "AGNI3628",
        "Library promise verdict differs",
        "The shipped source and recorded library contract disagree. Rebuild and review the package.");

    public static readonly DiagnosticCodeInfo LibraryAssumptionChanged = new(
        "AGNI3629",
        "Library assumptions changed",
        "The library promises taken on trust have changed. Review them and approve the caller again.");

    public static readonly DiagnosticCodeInfo LibraryPromiseBroken = new(
        "AGNI3630",
        "Library promise is broken",
        "agni verify found an input that breaks a promise of the library, so agni build refuses to build it and writes nothing into bin/. "
        + "The message names the promise and the input that breaks it; fix the function or its promise, then build again.");

    public static readonly DiagnosticCodeInfo LibraryPackNeedsAuthors = new(
        "AGNI3631",
        "Library package has no authors or description",
        "agni build --pack writes a NuGet package, and a package names who made it and what it is for. Add lines such as "
        + "authors = \"Asha Rao\" and description = \"Prices for a small shop.\" to agni.toml and build again.");

    public static readonly DiagnosticCodeInfo LibraryBuiltByOlderAgni = new(
        "AGNI3632",
        "Library built by an older Agni",
        "The library was built by an Agni from before 1.0 and has records or choices whose runtime marker Agni 1.0 no longer lets other "
        + "libraries use, so a program using it would crash when it loads them. Rebuild the library with Agni 1.0 (agni build --pack) and use the new package.");

    public static readonly DiagnosticCodeInfo AssistNeedsModel = new(
        "AGNI3650",
        "Assist needs a model connection",
        "agni assist asks an AI model for code, and no model connection is set. Set AGNI_MODEL_A to the program that answers; nothing was sent.");

    public static readonly DiagnosticCodeInfo AssistReplyMalformed = new(
        "AGNI3651",
        "Model reply is not usable Agni",
        "The model reply was empty, was not Agni, or named nothing to place. The problem is sent back to the model and the round counts.");

    public static readonly DiagnosticCodeInfo AssistReplyTooLong = new(
        "AGNI3652",
        "Model reply is too long",
        "A reply to agni assist may have at most 60,000 characters. The longer reply was not read; the problem is sent back to the model and the round counts.");

    public static readonly DiagnosticCodeInfo AssistReplyNotPlaced = new(
        "AGNI3653",
        "Model reply cannot be placed",
        "agni assist places whole new or changed functions, lemmas and records, and new type declarations with where rules in the named file. A reply that changes the first line of an existing function, changes an existing type declaration, changes another file or holds other items is sent back to the model.");

    public static readonly DiagnosticCodeInfo AssistRoundsUsedUp = new(
        "AGNI3654",
        "Assist used up its rounds",
        "Every round ended with a problem, so the file was not changed. Run again with a clearer task, or fix the reported problems by hand.");

    public static readonly DiagnosticCodeInfo AssistStoppedByLock = new(
        "AGNI3655",
        "The approval lock stopped assist",
        "The proposed code changes what a person approved, so the file was not changed and the proposal was saved beside it as a .assist file. A person reads it and approves with agni contracts --approve.");

    public static readonly DiagnosticCodeInfo AssistModelFailed = new(
        "AGNI3656",
        "The model connection failed",
        "The model program did not answer, failed, or went over its time limit of 120 seconds. Nothing more was sent and the file was not changed.");

    public static readonly DiagnosticCodeInfo AssistKitMissing = new(
        "AGNI3657",
        "The Agni kit was not found",
        "agni assist sends the kit's SKILL.md with every request, and skills/agni/SKILL.md was not found next to agni or above it. Nothing was sent.");

    public static readonly DiagnosticCodeInfo AssistFileChanged = new(
        "AGNI3658",
        "The file changed while assist ran",
        "The file on disk is no longer the one agni assist started from, so it was not overwritten. The proposal was saved beside it as a .assist file.");

    public static readonly DiagnosticCodeInfo PackageUseWithoutProject = new(
        "AGNI3670",
        "Package used without a project file",
        "A use package line needs a project file: packages are listed with their exact versions in agni.toml, "
        + "beside the program or in a folder above it. Create agni.toml (agni new makes one) and list the package under [packages].");

    public static readonly DiagnosticCodeInfo PackageNotListed = new(
        "AGNI3671",
        "Package not listed in the project file",
        "Every package named in a use package line must be listed under [packages] in agni.toml with one exact version, "
        + "as in Humanizer = \"2.14.1\". Add the line to agni.toml or correct the package name.");

    public static readonly DiagnosticCodeInfo PackageNotFound = new(
        "AGNI3672",
        "Package not found",
        "The .NET SDK found no package with this name and exact version in the package sources this machine is set up with. "
        + "Correct the name or version in agni.toml, or add the package source to nuget.config.");

    public static readonly DiagnosticCodeInfo PackageRestoreFailed = new(
        "AGNI3673",
        "Package operation failed",
        "Projects with packages need a working .NET SDK. Fix the reported SDK, package source or file problem and run the command again.");

    public static readonly DiagnosticCodeInfo PackageHashChanged = new(
        "AGNI3674",
        "Package content changed",
        "agni.lock records the content hash of every package. The package downloaded now has a different hash, so it is not "
        + "the package that was used before. Find out why the package changed; delete its line from agni.lock only if the new "
        + "content is trusted.");

    public static readonly DiagnosticCodeInfo PackageNoLibrary = new(
        "AGNI3675",
        "Package has no library for the target",
        "The package has no .NET library for the project's target, so nothing in it can be called. Use a version of the "
        + "package that supports the target, or another package.");

    public static readonly DiagnosticCodeInfo PackageLockNotUnderstood = new(
        "AGNI3676",
        "Lock file line not understood",
        "agni.lock is written by Agni: each line names a package, its exact version and its content hash, as in "
        + "Humanizer 2.14.1 sha512-... Undo the hand edit, or delete agni.lock to have it written again.");

    public static readonly DiagnosticCodeInfo PackageVersionConflict = new(
        "AGNI3677",
        "Package versions conflict",
        "Two packages need different versions of the same package or library, and the exact versions in agni.toml do not "
        + "agree with them. Change the versions in agni.toml so that every package gets a version it accepts.");

    public static readonly DiagnosticCodeInfo ForeignObjectCompared = new(
        "AGNI3610",
        "Opaque .NET object compared",
        "Compare a plain value obtained from a binding.");

    public static readonly DiagnosticCodeInfo ForeignObjectPrinted = new(
        "AGNI3611",
        "Opaque .NET object printed",
        "Print a plain value obtained from a binding.");

    public static readonly DiagnosticCodeInfo ForeignObjectInPromise = new(
        "AGNI3612",
        "Opaque .NET object in a promise",
        "Keep opaque .NET objects out of promises.");

    public static readonly DiagnosticCodeInfo ForeignObjectInParallel = new(
        "AGNI3613",
        "Opaque .NET object shared with parallel work",
        "Keep opaque .NET objects local to the task that uses them.");

    public static readonly DiagnosticCodeInfo ForeignObjectInKeeperRule = new(
        "AGNI3614",
        "Opaque .NET object in a keeper rule",
        "Keep opaque .NET objects out of keeper rules.");

    public static readonly DiagnosticCodeInfo ForeignPropertyShape = new(
        "AGNI3615",
        "Wrong foreign property binding shape",
        "Use the public instance accessor and its receiver and value parameters.");

    public static readonly DiagnosticCodeInfo ForeignObjectInTypeRule = new(
        "AGNI3616",
        "Opaque .NET object in a type rule",
        "Keep opaque .NET objects out of type rules.");

    public static readonly DiagnosticCodeInfo ForeignObjectDeclarationWrong = new(
        "AGNI3617",
        "Invalid opaque .NET object declaration",
        "Declare one fresh name for a supported .NET class, interface, or non-generic boxable struct per foreign block.");

    public static readonly DiagnosticCodeInfo ForeignObjectInClosure = new(
        "AGNI3618",
        "Opaque .NET object captured in an inline function",
        "Pass the object explicitly to a named function.");

    public static readonly DiagnosticCodeInfo NoCacheNotApplicable = new(
        "AGNI3640",
        "Command keeps no proof cache",
        "--no-cache turns off the proof cache, which only agni check, agni verify and agni build use. Remove --no-cache from other commands.");

    public static readonly DiagnosticCodeInfo FileNotWritten = new(
        "AGNI3680",
        "A file could not be written",
        "agni could not write a file it needs, such as the output in bin/, a saved test or a baseline, because the folder or file "
        + "is read-only or another program is using it. The message names the file. Make it writable, or wait for the other "
        + "program to finish, and run the command again.");

    public static readonly DiagnosticCodeInfo RuntimeVersionMixed = new(
        "AGNI3681",
        "Output folder holds another Agni version",
        "The output folder already holds Agni.Runtime.dll from another Agni version, and programs built by different Agni versions "
        + "cannot share one folder, so the build wrote nothing. Delete the old outputs in that folder (with Agni.Sdk, run "
        + "dotnet clean), then build again.");

    public static readonly DiagnosticCodeInfo ForeignGenericBinding = new(
        "AGNI3690",
        "Invalid generic .NET binding",
        "Match the .NET generic signature and use supported type arguments.");

    public static readonly DiagnosticCodeInfo DatabaseSectionMissing = new(
        "AGNI3700",
        "The program does not say which database it uses",
        "A program that uses a database names its kind in agni.toml, under [database], as in kind = \"sqlite\". The kind is sqlite, postgresql or sqlserver. The address is never written there; it comes from DATABASE_URL.");

    public static readonly DiagnosticCodeInfo DatabaseCommandNotSql = new(
        "AGNI3701",
        "A database command is written sql\"...\"",
        "The first thing given to a database function is the command itself, written in the code as sql\"...\". Ordinary text and variables are refused, because a value from outside could then become part of the command. Mark each value $1, $2 and give it after the command.");

    public static readonly DiagnosticCodeInfo SqlCommandMisplaced = new(
        "AGNI3702",
        "A database command stands on its own",
        "sql\"...\" is not a text. It can only be written as the first thing given to a database function such as db.read or db.change.");

    public static readonly DiagnosticCodeInfo SqlCommandHasBraces = new(
        "AGNI3703",
        "A value is inserted into a database command",
        "Nothing is inserted into a command with { }. Write $1, $2 where the values belong, and give the values after the command in that order.");

    public static readonly DiagnosticCodeInfo SqlCommandRefused = new(
        "AGNI3704",
        "Database command not allowed",
        "A read is one select, and a change is one insert, update or delete. The message says which part of the command is not allowed and what to write instead.");

    public static readonly DiagnosticCodeInfo DatabaseValueCount = new(
        "AGNI3705",
        "Wrong number of values for a command",
        "Every $1, $2 in the command needs one value after the command, in that order. The same $1 may be used more than once.");

    public static readonly DiagnosticCodeInfo DatabaseValueWrong = new(
        "AGNI3706",
        "This cannot be given to a command as a value",
        "A value is an Int, Float, Bool or Text, a type with a rule over one of them, or such a type with '?'. A List<Int> or List<Text> is allowed only where the command says in ($1). Values have no names, and 'most:' comes last.");

    public static readonly DiagnosticCodeInfo DatabaseMostWrong = new(
        "AGNI3707",
        "'most:' is missing or not allowed",
        "read, change, change_many and change_read say with 'most:' how many rows they may touch, so that a mistake cannot read or change a whole table. The number is at least 1. read_one never takes more than one row, so it has no 'most:'.");

    public static readonly DiagnosticCodeInfo DatabaseRowTypeUnknown = new(
        "AGNI3708",
        "The type of the rows is not written",
        "Agni puts each row into a record of the program, so the record's type must be written where the result is kept, as in let items: List<Item> = await db.read(...)?.");

    public static readonly DiagnosticCodeInfo DatabaseRowTypeWrong = new(
        "AGNI3709",
        "Rows do not fit this type",
        "A row goes into a record whose fields are Int, Float, Bool or Text, a type with a rule over one of them, or such a type with '?'.");

    public static readonly DiagnosticCodeInfo DatabaseChangesOff = new(
        "AGNI3710",
        "This program may not change the database",
        "A program only reads unless agni.toml says changes = true under [database]. Add that line if the program is meant to change data.");

    public static readonly DiagnosticCodeInfo DatabaseCommandNotDescribed = new(
        "AGNI3711",
        "The command was not checked against the database",
        "Every command is checked against the real database once, and the answer is saved in agni.database.json. Run 'agni database check' after a command is new or changed.");

    public static readonly DiagnosticCodeInfo DatabaseCommandDoesNotFit = new(
        "AGNI3712",
        "The command does not fit the program's types",
        "The database gives or expects another type than the program uses. The message names the value or the column. Change the type in the program, or convert the value in the command.");

    public static readonly DiagnosticCodeInfo DatabaseChangeRecordMissing = new(
        "AGNI3713",
        "The database has no table for the record of changes",
        "Every change is recorded in a table of the same database. Run 'agni database check'; it shows the command that creates this table. A person runs it once.");

    public static readonly DiagnosticCodeInfo DatabaseMisplaced = new(
        "AGNI3714",
        "A Database cannot be kept here",
        "A Database can be a parameter, a local value or the success part of a Result. It cannot be kept in a record, a list, a map or another type.");

    public static readonly DiagnosticCodeInfo DatabaseUsedAsValue = new(
        "AGNI3715",
        "This cannot be done with a Database or DbError",
        "A Database comes only from open_database(), and a DbError only from a database function. They cannot be made by hand, and a Database cannot be compared or inserted into a text.");

    public static readonly DiagnosticCodeInfo DatabaseLimitWrong = new(
        "AGNI3716",
        "The time limit is too small or too large",
        "with_limit takes the number of seconds a command may take, from 1 to 3,600 (one hour). A command that runs longer can make others wait.");

    public static readonly DiagnosticCodeInfo DatabaseReadInLoop = new(
        "AGNI3717",
        "A read inside a loop",
        "A read inside a loop asks the database once for every turn, which is slow. Read all the rows with one command before the loop, for example with in ($1) and a list.");

    public static readonly DiagnosticCodeInfo DatabaseMostVeryLarge = new(
        "AGNI3718",
        "Very many rows at once",
        "All rows of one read are held in memory, and a change of very many rows makes others wait. Work in parts of at most 100,000 rows.");

    public static readonly DiagnosticCodeInfo DatabaseInParallel = new(
        "AGNI3719",
        "The database is used in parallel work",
        "A task of a parallel block cannot use the database, not even through a function it calls. Read from the database "
        + "first, then calculate in parallel.");

    public static readonly DiagnosticCodeInfo TransactionNeedsDatabase = new(
        "AGNI3730",
        "Transaction without a database",
        "Write a local or a parameter of type Database after 'transaction', as in 'await transaction db { ... }?'.");

    public static readonly DiagnosticCodeInfo TransactionWithoutAwait = new(
        "AGNI3731",
        "Transaction without await",
        "A transaction waits for the database, so write 'await transaction db { ... }?'.");

    public static readonly DiagnosticCodeInfo TransactionNeedsChanges = new(
        "AGNI3732",
        "Transaction in a program that may not change data",
        "Write 'changes = true' under [database] in agni.toml if this program may change data.");

    public static readonly DiagnosticCodeInfo TransactionInsideTransaction = new(
        "AGNI3733",
        "Transaction inside another transaction",
        "Put the work into one transaction, or write the second one after the first.");

    public static readonly DiagnosticCodeInfo LeavingTransaction = new(
        "AGNI3734",
        "Leaving a transaction block early",
        "'return', 'break' and 'continue' cannot leave a transaction block. Decide after the block, or use '?' on a database call to undo everything.");

    public static readonly DiagnosticCodeInfo TransactionWait = new(
        "AGNI3735",
        "Waiting for something else inside a transaction",
        "Inside a transaction block only calls on its own database may wait. Do the other waiting before or after the block.");

    public static readonly DiagnosticCodeInfo TransactionFailureType = new(
        "AGNI3736",
        "Wrong failure type inside a transaction",
        "'?' inside a transaction block passes on a DbError or a failure or absence the surrounding function can return. Handle other cases with 'match'.");

    public static readonly DiagnosticCodeInfo TransactionDatabaseView = new(
        "AGNI3737",
        "Database settings changed inside a transaction",
        "Use 'for_user' and 'with_limit' before the block, then write 'transaction' with the database they give.");

    public static readonly DiagnosticCodeInfo DatabaseProjectRequired = new(
        "AGNI3740",
        "Add a [database] section to agni.toml",
        "'agni database check' works for a program whose agni.toml has a [database] section. Add [database] and a line such as kind = \"sqlite\" below it.");

    public static readonly DiagnosticCodeInfo DatabaseCheckConnection = new(
        "AGNI3741",
        "Check DATABASE_URL and make sure the database is available",
        "'agni database check' opens the real database. The machine setting DATABASE_URL holds its address and password; they never stand in the code or in agni.toml. Set it, make sure the database is running, and try again.");

    public static readonly DiagnosticCodeInfo DatabaseCommandMismatch = new(
        "AGNI3742",
        "Check the command and its types against the database",
        "The database was asked about this command and does not accept it, or its values or columns do not fit the Agni types. Correct the command, the values or the record, and check again.");

    public static readonly DiagnosticCodeInfo DatabaseChangeRecordRequired = new(
        "AGNI3743",
        "Ask the database owner to set up agni_changes",
        "Every change is recorded in the table agni_changes in the same transaction. The commands that create it are shown. A person who owns the database runs them once; Agni never changes the structure of a database.");

    public static readonly DiagnosticCodeInfo DatabaseDescriptionNotWritten = new(
        "AGNI3744",
        "Check that Agni can write agni.database.json",
        "The answers of the database are saved in agni.database.json next to agni.toml. Make sure this file and its folder can be written, and run the check again.");

    public static readonly DiagnosticCodeInfo DatabaseCommandNotApproved = new(
        "AGNI3755",
        "Database command not approved",
        "A person approves every database command once, before agni build, run or test uses it. This one is new, or its text or "
        + "use changed since the approval. Ask a person to read the command shown and to run 'agni contracts name.agni --approve'. "
        + "Moving an approved command to another place needs no new approval.");

    public static readonly DiagnosticCodeInfo ProjectDatabaseInLibrary = new(
        "AGNI3764",
        "Database settings in a library",
        "Only a program can use a database. Remove [database] from the library's agni.toml, and put it in the agni.toml of the program that uses the library.");

    public static readonly DiagnosticCodeInfo ProjectDatabaseUnknownKey = new(
        "AGNI3765",
        "Use kind or changes under [database]",
        "The [database] section has two settings: kind, the kind of database, and changes, whether the program may change data.");

    public static readonly DiagnosticCodeInfo ProjectDatabaseKindInvalid = new(
        "AGNI3766",
        "Set kind to \"sqlite\", \"postgresql\" or \"sqlserver\" under [database]",
        "kind says which database the program uses: \"sqlite\", \"postgresql\" or \"sqlserver\".");

    public static readonly DiagnosticCodeInfo ProjectDatabaseChangesInvalid = new(
        "AGNI3767",
        "Write changes = true or changes = false",
        "changes = true lets the program change data. Without this line, or with false, it may only read.");

    public static readonly DiagnosticCodeInfo ProjectDatabaseSectionRepeated = new(
        "AGNI3768",
        "Keep one [database] section",
        "A program uses one kind of database, so agni.toml has one [database] section with each setting once.");

    public static readonly DiagnosticCodeInfo ProjectDatabaseCredentials = new(
        "AGNI3769",
        "Put the connection address in DATABASE_URL",
        "An address often holds a password, and agni.toml is shared with others. Set the machine setting DATABASE_URL instead and remove this line.");

    public static readonly DiagnosticCodeInfo DatabaseForeignBlock = new(
        "AGNI3770",
        "Database library in a foreign block",
        "Use open_database() and db to access the database.");

    public static readonly DiagnosticCodeInfo DatabasePackageUse = new(
        "AGNI3771",
        "Database library in a package use",
        "Use open_database() and db to access the database.");

    public static readonly DiagnosticCodeInfo DatabaseForeignSignature = new(
        "AGNI3772",
        "Database library in a foreign signature",
        "Use open_database() and db to access the database.");

    public static readonly DiagnosticCodeInfo ProjectWebInLibrary = new(
        "AGNI3780",
        "Web settings in a library",
        "Put [web] in the program's agni.toml.");

    public static readonly DiagnosticCodeInfo ProjectWebUnknownKey = new(
        "AGNI3781",
        "Unknown web setting",
        "Use calls, redirects or other_sites under [web].");

    public static readonly DiagnosticCodeInfo ProjectWebInvalidSite = new(
        "AGNI3782",
        "Web setting needs HTTPS sites",
        "Write a comma-separated list of HTTPS sites without credentials, paths, queries or fragments.");

    public static readonly DiagnosticCodeInfo JsonTypeUnknown = new(
        "AGNI3800",
        "JSON type not known",
        "Write the type where the result is kept, as in 'let order: Order = from_json(text)?'.");

    public static readonly DiagnosticCodeInfo JsonTypeWrong = new(
        "AGNI3801",
        "Type cannot be JSON",
        "Use Int, Float, Bool, Text, Byte, types with a rule, T?, List, Set, Map with Text keys, records and choices.");

    public static readonly DiagnosticCodeInfo JsonNameWrong = new(
        "AGNI3802",
        "JSON name not usable",
        "Write a name of its own in quotes, as in json \"itemId\".");

    public static readonly DiagnosticCodeInfo JsonAsTextWrong = new(
        "AGNI3803",
        "'as text' on something else than a whole number",
        "Write 'as text' only after a field that holds an Int.");

    public static readonly DiagnosticCodeInfo JsonOptionWrong = new(
        "AGNI3804",
        "from_json option not usable",
        "Write 'most:' from 1 to 1_000_000 and 'ignore_unknown: true' after the text.");

    public static readonly DiagnosticCodeInfo JsonErrorMade = new(
        "AGNI3805",
        "JsonError made by hand",
        "Declare a record or a choice for your own failures.");

    public static readonly DiagnosticCodeInfo OwnerSqlCommand = new(
        "AGNI3860",
        "Command does not establish row ownership",
        "Write a supported database command and guard every owned table.");

    public static readonly DiagnosticCodeInfo OwnerSqlStructure = new(
        "AGNI3861",
        "Database structure does not support the owner rule",
        "Use saved tables and columns, and add a matching foreign key for each through rule.");

    public static readonly DiagnosticCodeInfo OwnerSqlType = new(
        "AGNI3862",
        "Database values have incompatible types",
        "Compare or store values with matching types.");

    public static readonly DiagnosticCodeInfo SecretShown = new(
        "AGNI3820",
        "Secret shown",
        "A Secret is never printed, put in a text, written as JSON, used as Text or given to .NET. Keep it in its Secret field and pass it on as a Secret.");

    public static readonly DiagnosticCodeInfo SecretCompared = new(
        "AGNI3821",
        "Secret compared with ==",
        "Compare two Secrets with same_secret(a, b), which takes the same time for every pair.");

    public static readonly DiagnosticCodeInfo SecretAsKey = new(
        "AGNI3822",
        "Secret as a key or set item",
        "Keep the Secret in a record field; use another value, such as an id, as the key.");

    public static readonly DiagnosticCodeInfo SecretInUnwrap = new(
        "AGNI3823",
        "Secret in an unwrap message",
        "Handle the Err case with match or ?, so the Secret is never put in a stop message.");

    public static readonly DiagnosticCodeInfo TestSecretOutsideTests = new(
        "AGNI3824",
        "test_secret outside tests",
        "Use test_secret only in a test block or in a function that only tests reach.");

    public static readonly DiagnosticCodeInfo SecretInGeneric = new(
        "AGNI3825",
        "Secret given to a type parameter or an interface",
        "Write a function or record that takes the Secret, or the record that holds it, by its own type.");

    public static readonly DiagnosticCodeInfo CheckedValueWritten = new(
        "AGNI3826",
        "Written value does not fit its type",
        "Write a value of the right form, as in \"2026-12-25\" for a Date.");

    public static readonly DiagnosticCodeInfo CheckedValueUnchecked = new(
        "AGNI3827",
        "Text used as a checked value",
        "Check the text with Type.from(text), which gives a Result, and handle the Err case.");

    public static readonly DiagnosticCodeInfo RouteNotAboveFunction = new(
        "AGNI3880",
        "Route line not directly above a function",
        "A route line such as 'get \"/items/{id}\" access public' stands on the line directly above the function that answers it, below the intent comment. Move it there, or remove it.");

    public static readonly DiagnosticCodeInfo RouteLineWrong = new(
        "AGNI3881",
        "Route line cannot be read",
        "A route line is written method, address, 'access' and who may call, then optionally 'needs' and 'with', always in this order, as in 'put \"/items/{id}\" access Staff needs fresh with seconds: 60'.");

    public static readonly DiagnosticCodeInfo RouteAddressWrong = new(
        "AGNI3882",
        "Route address not usable",
        "An address starts with '/', has pieces split by '/', each a fixed word of lower-case letters, digits and -_.~ or exactly one {name}, and may end with ?name={parameter}&... . It has no empty piece, no '.' or '..' piece and no '/' at the end.");

    public static readonly DiagnosticCodeInfo RouteAddressReserved = new(
        "AGNI3883",
        "Route address belongs to the framework",
        "Addresses below /account and /health are answered by the framework itself. Choose another first piece.");

    public static readonly DiagnosticCodeInfo RouteAccessWrong = new(
        "AGNI3884",
        "Route access not usable",
        "After 'access' stands 'public' alone, or 'signed_in', roles and 'key Name' joined by 'or'. 'signed_in' and a role do not stand together, because every signed-in person already gets in. Roles are cases without fields of one choice used by every route; keys are cases without fields of one other choice.");

    public static readonly DiagnosticCodeInfo RouteNeedsWrong = new(
        "AGNI3885",
        "Route needs not usable",
        "'needs' lists 'fresh' and 'device', each once, and only on a route that every caller reaches as a signed-in person: not with 'public' or 'key'.");

    public static readonly DiagnosticCodeInfo RouteLimitWrong = new(
        "AGNI3886",
        "Route limit not usable",
        "'with' sets body: (bytes, at most 104_857_600), seconds: (at most 300), rows: (at most 1000) and per_minute: (at most 6000), each once and at least 1.");

    public static readonly DiagnosticCodeInfo RouteNameNotFound = new(
        "AGNI3887",
        "Address name without a parameter",
        "Every {name} in the address fills the parameter of that name, and each name is used once. Rename the piece or add the parameter.");

    public static readonly DiagnosticCodeInfo RouteParameterNotFilled = new(
        "AGNI3888",
        "Parameter that nothing fills",
        "A parameter of a route function is filled by a {name} of the address, by 'header \"Name\"', by the body (a record) or by a type the framework hands over, such as Database.");

    public static readonly DiagnosticCodeInfo RouteValueTypeWrong = new(
        "AGNI3889",
        "Value type not usable in an address or header",
        "Values from the path, the query or a header are Int, Float, Bool, Text, range types or choices without fields. Only query and header values may be optional with T?.");

    public static readonly DiagnosticCodeInfo RouteBodyWrong = new(
        "AGNI3890",
        "Body not usable",
        "A route has at most one body: a record read from JSON, or a record marked 'form'. get and delete have no body.");

    public static readonly DiagnosticCodeInfo RouteFunctionWrong = new(
        "AGNI3891",
        "Function cannot answer a route",
        "A route function is a plain function or async function: not generic, not a sequence, not a lemma, without mut parameters and without function values as parameters.");

    public static readonly DiagnosticCodeInfo RouteClash = new(
        "AGNI3892",
        "Two routes with the same address shape",
        "Two routes with the same method have the same address shape, such as /items/{id} and /items/{name}. Change one address or its method.");

    public static readonly DiagnosticCodeInfo RouteOutsideWebProgram = new(
        "AGNI3893",
        "Route outside a web program",
        "Routes stand only in programs whose agni.toml has a [web] part. A library and a proof file cannot have routes.");

    public static readonly DiagnosticCodeInfo RouteMarkWithoutRoute = new(
        "AGNI3894",
        "'form' or 'header' outside a route",
        "'form' and 'header \"Name\"' after a parameter type belong to functions with a route line. Remove the mark or add the route line.");

    public static IReadOnlyList<DiagnosticCodeInfo> All { get; } =
    [
        NoPackagesAllowed,
        UnknownCharacter,
        SemicolonNotUsed,
        TextNotClosed,
        UnknownEscape,
        BadCharacterEscape,
        TextInsertNotClosed,
        WholeNumberTooBig,
        DecimalNumberTooBig,
        MalformedNumber,
        MisplacedUnderscore,
        LeadingZero,
        UnexpectedToken,
        MissingToken,
        MissingClosingBracket,
        ExpectedExpression,
        ExpectedStatement,
        ExpectedItem,
        ComparisonsDoNotChain,
        NotYetSupported,
        NestingTooDeep,
        ExpectedEndOfLine,
        RangesDoNotChain,
        ExpectedType,
        UseLineAfterDeclaration,
        CannotAssign,
        PubNotAllowed,
        OneDeclarationPerLine,
        ExpectedPattern,
        ExpectedField,
        ExpectedCase,
        CommaAfterArm,
        ForeignNeedsTypeName,
        ForeignOnlyFunctionLines,
        ForeignFunctionHasBody,
        UnknownName,
        UnknownType,
        FunctionDeclaredTwice,
        NameAlreadyUsed,
        TypeMismatch,
        IntAndFloatMixed,
        OperatorNotForType,
        CannotChange,
        WrongArgumentCount,
        NotAFunction,
        MissingReturn,
        UnusedResult,
        IfWithoutElseHasNoValue,
        OutsideLoop,
        ArgumentNameMismatch,
        NameStyle,
        MainShape,
        NothingReturnWritten,
        TestNameNotFixed,
        TestNameUsedTwice,
        UnderscoreNotAName,
        NoValueToUse,
        NothingToIgnore,
        NothingIsNotAValueType,
        LineNeverRuns,
        WrittenNumbersOverflow,
        WrittenDivisionByZero,
        EmptyTextToFind,
        UnknownField,
        MissingCase,
        TypeDeclaredTwice,
        FieldDeclaredTwice,
        FieldsNotGiven,
        UnknownCase,
        PatternFieldCount,
        ArmNeverRuns,
        ChoiceFieldRead,
        ChoiceWithoutCases,
        FunctionNamedLikeMember,
        RecordContainsItself,
        ForeignTypeNotFound,
        ForeignMemberNotFound,
        ForeignNoMatchingOverload,
        ForeignReturnTypeWrong,
        ForeignResultMayBeAbsent,
        ForeignFailureType,
        ForeignBindingNamedTwice,
        ForeignNotCompared,
        NumberDoesNotFitByte,
        AbsentValueNotHandled,
        FailureNotHandled,
        ResultIgnored,
        NowhereToPassOn,
        NothingToPassOn,
        CaseTypeNotKnown,
        ResultTypeShape,
        AbsentTwice,
        MutMissingAtCall,
        OwnedMissingAtCall,
        MarkerDoesNotMatch,
        NotAChangeablePlace,
        UsedAfterHandedOver,
        TwoChangesAtOnce,
        ChangedAfterFrozen,
        MutFunctionOutsideRecord,
        FrozenWithoutEffect,
        AwaitMissing,
        AwaitOutsideAsync,
        NothingToAwait,
        ForeignAsyncMismatch,
        AsyncCannotChange,
        PromiseHasSideEffect,
        ResultOutsideEnsures,
        OldOutsideEnsures,
        PromiseLeaves,
        RequiresOnMain,
        RequiresAfterEnsures,
        PromiseOnBinding,
        CollectionTypeNotKnown,
        TypeArgumentsShape,
        TypeParameterNotKnown,
        CollectionCopied,
        CannotLoopOver,
        FunctionValueReachesOut,
        FunctionValueTypeNotKnown,
        UncheckedConversion,
        ForeignGivesRangeType,
        RangeTypeCalled,
        RangeTypeFunctionUnknown,
        WrittenValueBreaksRule,
        RangeTypeWithoutRule,
        RangeRuleLoops,
        RangeTypesDependOnEachOther,
        RangeRuleMayStop,
        RangeRuleCallMayStop,
        RangeRuleNeverHolds,
        PromiseChangedSinceApproval,
        PromiseNotApproved,
        PromiseRemovedSinceApproval,
        VerdictLowered,
        ForeignNotApproved,
        AssumptionCountRaised,
        BaselineUnreadable,
        BaselineWithoutSource,
        ExampleRejected,
        JsonNamesNotApproved,
        IntentLineMissing,
        ExampleChanged,
        ImportantNeedsTwoApprovals,
        ImportantFunctionUnknown,
        ApprovalNameRequired,
        OpenReReviewFlags,
        QuantifierOutsidePromise,
        QuantifierSource,
        DecreasesTwice,
        DecreasesOnFor,
        LoopValueInInvariant,
        LemmaCallPlace,
        LemmaBodyStep,
        LemmaHeader,
        CalcStep,
        ProofHole,
        HoleSpelling,
        ProofFileContent,
        DependsOnProofFile,
        ShiftCountOutOfRange,
        EditTargetNotFound,
        EditTargetAmbiguous,
        EditTextDoesNotFit,
        EditWouldAddErrors,
        EditFileDoesNotParse,
        EditLockedPromiseWithErrors,
        KeeperReachedOutsideWith,
        WithTargetNotAllowed,
        WithTargetTwice,
        WaitingInsideVisit,
        NestedVisit,
        KeeperInPromise,
        VisitInFunctionValue,
        KeeperComparedOrPrinted,
        KeeperAssignedWhole,
        ParallelWithoutAwait,
        ParallelNeedsTwoItems,
        WaitingInsideTask,
        LeavingInsideTask,
        TaskReadsVar,
        TasksShareChangeable,
        OwnedInTwoTasks,
        ParallelResultsNotTakenApart,
        LetPatternOnlyForParallel,
        LetPatternCountMismatch,
        ApprovalQualityRequired,
        ApprovalFindingsUnseen,
        ExplainSubjectMalformed,
        ExplainTargetNotFound,
        InterfaceMemberMissing,
        InterfaceSignatureMismatch,
        InterfaceImplementationRequires,
        ProvidedTypeIsNotInterface,
        InterfaceProvidedTwice,
        TypeParameterNeedsLimit,
        TypeArgumentLacksLimit,
        InvalidTypeLimit,
        InterfaceMemberExpected,
        InterfaceMemberBody,
        InterfaceHeader,
        ProvidedInterfaceName,
        GenericDataArguments,
        ExpandingGenericData,
        YieldOutsideSequence,
        SequenceMissingYield,
        SequenceReturnValue,
        SequenceWaiting,
        SequenceParameter,
        SequenceEnsures,
        SequenceComparison,
        SequencePrinting,
        SequenceQuantifier,
        SequenceYieldType,
        SequenceLoopDecreases,
        SequenceLoopChange,
        SequenceTypeArguments,
        SequenceMethod,
        RefiningFunctionMissing,
        RefiningSignatureMismatch,
        RefiningFunctionRequires,
        RefiningFunctionExtra,
        InvalidRefinementTarget,
        InvalidRefinesLine,
        ModuleFileMissing,
        ModuleUseCircle,
        ModuleNameConflict,
        ModuleMemberPrivate,
        PublicSignaturePrivateType,
        CrossingFunctionOrSequence,
        ProjectFileLineNotUnderstood,
        ProjectFileUnknownKey,
        ProjectFileWrittenTwice,
        ProjectFileValueNotText,
        ProjectFileUnknownSection,
        ProjectNameInvalid,
        ProjectVersionInvalid,
        ProjectTargetUnsupported,
        ProjectKindInvalid,
        PackageVersionNotExact,
        ForeignObjectCompared,
        ForeignObjectPrinted,
        ForeignObjectInPromise,
        ForeignObjectInParallel,
        ForeignObjectInKeeperRule,
        ForeignPropertyShape,
        ForeignObjectInTypeRule,
        ForeignObjectDeclarationWrong,
        ForeignObjectInClosure,
        BuildFailed,
        LibraryNeedsName,
        LibraryPackNeedsVersion,
        PackNeedsLibrary,
        LibraryContractMissing,
        LibraryContractUnreadable,
        LibraryContractNewer,
        LibraryPackageUnreadable,
        LibraryImportInvalid,
        LibraryVerdictChanged,
        LibraryAssumptionChanged,
        LibraryPromiseBroken,
        LibraryPackNeedsAuthors,
        LibraryBuiltByOlderAgni,
        NoCacheNotApplicable,
        AssistNeedsModel,
        AssistReplyMalformed,
        AssistReplyTooLong,
        AssistReplyNotPlaced,
        AssistRoundsUsedUp,
        AssistStoppedByLock,
        AssistModelFailed,
        AssistKitMissing,
        AssistFileChanged,
        PackageUseWithoutProject,
        PackageNotListed,
        PackageNotFound,
        PackageRestoreFailed,
        PackageHashChanged,
        PackageNoLibrary,
        PackageLockNotUnderstood,
        PackageVersionConflict,
        FileNotWritten,
        RuntimeVersionMixed,
        ForeignGenericBinding,
        DatabaseSectionMissing,
        DatabaseCommandNotSql,
        SqlCommandMisplaced,
        SqlCommandHasBraces,
        SqlCommandRefused,
        DatabaseValueCount,
        DatabaseValueWrong,
        DatabaseMostWrong,
        DatabaseRowTypeUnknown,
        DatabaseRowTypeWrong,
        DatabaseChangesOff,
        DatabaseCommandNotDescribed,
        DatabaseCommandDoesNotFit,
        DatabaseChangeRecordMissing,
        DatabaseMisplaced,
        DatabaseUsedAsValue,
        DatabaseLimitWrong,
        DatabaseReadInLoop,
        DatabaseMostVeryLarge,
        DatabaseInParallel,
        TransactionNeedsDatabase,
        TransactionWithoutAwait,
        TransactionNeedsChanges,
        TransactionInsideTransaction,
        LeavingTransaction,
        TransactionWait,
        TransactionFailureType,
        TransactionDatabaseView,
        DatabaseProjectRequired,
        DatabaseCheckConnection,
        DatabaseCommandMismatch,
        DatabaseChangeRecordRequired,
        DatabaseDescriptionNotWritten,
        DatabaseCommandNotApproved,
        ProjectDatabaseInLibrary,
        ProjectDatabaseUnknownKey,
        ProjectDatabaseKindInvalid,
        ProjectDatabaseChangesInvalid,
        ProjectDatabaseSectionRepeated,
        ProjectDatabaseCredentials,
        DatabaseForeignBlock,
        DatabasePackageUse,
        DatabaseForeignSignature,
        ProjectWebInLibrary,
        ProjectWebUnknownKey,
        ProjectWebInvalidSite,
        JsonTypeUnknown,
        JsonTypeWrong,
        JsonNameWrong,
        JsonAsTextWrong,
        JsonOptionWrong,
        JsonErrorMade,
        SecretShown,
        SecretCompared,
        SecretAsKey,
        SecretInUnwrap,
        TestSecretOutsideTests,
        SecretInGeneric,
        CheckedValueWritten,
        CheckedValueUnchecked,
        OwnerSqlCommand,
        OwnerSqlStructure,
        OwnerSqlType,
        TableLineCodes.TableLineWrong,
        TableLineCodes.TableLineOutsideWebProgram,
        TableLineCodes.TableDeclaredTwice,
        TableLineCodes.TableLineRoleWrong,
        TableLineCodes.TableNotDeclared,
        TableLineCodes.OwnerOutsideRoutes,
        TableLineCodes.OwnerOnOpenRoute,
        TableLineCodes.DatabaseTablesMissing,
        TableLineCodes.TableLineNotInStructure,
        TableLineCodes.RouteCommandListValue,
        RouteNotAboveFunction,
        RouteLineWrong,
        RouteAddressWrong,
        RouteAddressReserved,
        RouteAccessWrong,
        RouteNeedsWrong,
        RouteLimitWrong,
        RouteNameNotFound,
        RouteParameterNotFilled,
        RouteValueTypeWrong,
        RouteBodyWrong,
        RouteFunctionWrong,
        RouteClash,
        RouteOutsideWebProgram,
        RouteMarkWithoutRoute,
        PublicRouteCodes.PublicRouteNotApproved,
        PublicRouteCodes.PublicRouteApprovalRefused,
        .. RouteRuleCodes.First,
        FailureChoiceCodes.ChoiceFromField,
        FailureChoiceCodes.ChoiceFromTwice,
        FailureChoiceCodes.ChoiceFromSelf,
        FailureChoiceCodes.ChoiceStatusNeedsWeb,
        FailureChoiceCodes.ChoiceStatusNumber,
        FailureChoiceCodes.ChoiceStatusText,
        FailureChoiceCodes.ChoiceStatusMissing,
        SettingsCodes.SettingsRecordUnknown,
        SettingsCodes.SettingsFieldType,
        SettingsCodes.SettingsNameTaken,
        SettingsCodes.SettingsNameTwice,
        SettingsCodes.SettingsInTest,
        SettingsCodes.SettingsErrorMade,
        SettingsCodes.SettingsCallWrong,
        SettingsCodes.SettingsErrorHidden,
        .. WebSiteCodes.All,
        .. RouteRuleCodes.Second,
        .. AccountCodes.First,
        WebCallCodes.WebAddressWrong,
        WebCallCodes.WebAddressValuePlace,
        WebCallCodes.WebAddressValueType,
        WebCallCodes.WebSiteNotListed,
        WebCallCodes.WebCallsNeedWeb,
        WebCallCodes.WebCallAddressNotWritten,
        WebCallCodes.WebCallArgumentsWrong,
        WebCallCodes.WebCallTypeWrong,
        WebCallCodes.WebCallInTransaction,
        WebCallCodes.WebCallInGetRoute,
        WebCallCodes.WebCallNotAwaited,
        WebCallCodes.WebAddressMisplaced,
        WebCallCodes.CallErrorHidden,
        .. RouteRuleCodes.Third,
        .. AccountCodes.Second,
        .. FileRouteCodes.All,
        .. PageCodes.All,
        .. WebTestCodes.All,
        .. ProgramKeyCodes.All,
    ];

    public static DiagnosticCodeInfo? Find(string code)
    {
        foreach (DiagnosticCodeInfo info in All)
        {
            if (string.Equals(info.Code, code, StringComparison.Ordinal))
            {
                return info;
            }
        }

        return null;
    }

    public static bool IsWellFormed(string? code) =>
        code is { Length: 8 }
        && code.StartsWith("AGNI", StringComparison.Ordinal)
        && code.AsSpan(4).IndexOfAnyExceptInRange('0', '9') < 0;

    public static IReadOnlyList<string> Check(IReadOnlyList<DiagnosticCodeInfo> codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? previous = null;
        foreach (DiagnosticCodeInfo info in codes)
        {
            if (!IsWellFormed(info.Code))
            {
                problems.Add($"'{info.Code}' is not a code; codes are AGNI followed by four digits.");
            }

            if (!seen.Add(info.Code))
            {
                problems.Add($"{info.Code} is listed more than once.");
            }

            if (string.IsNullOrWhiteSpace(info.Title))
            {
                problems.Add($"{info.Code} has no title.");
            }

            if (string.IsNullOrWhiteSpace(info.Explanation))
            {
                problems.Add($"{info.Code} has no explanation.");
            }

            if (previous is not null && string.CompareOrdinal(previous, info.Code) > 0)
            {
                problems.Add($"{info.Code} comes after {previous}; keep the list in code order.");
            }

            previous = info.Code;
        }

        return problems;
    }
}
