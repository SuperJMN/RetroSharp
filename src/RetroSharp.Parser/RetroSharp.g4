grammar RetroSharp;

// We define the main rule that starts parsing the file
program: (importDeclaration | usingDeclaration)* topLevelDeclaration* EOF;

// A rule of its own, so that error recovery resynchronizes at each declaration instead of consuming up to the end of the file.
topLevelDeclaration: typeAliasDeclaration | constDeclaration | constArrayDeclaration | enumDeclaration | interfaceDeclaration | unionDeclaration | aggregateDeclaration | invalidClass | variableDeclaration | externFunction | function;

importDeclaration: 'import' qualifiedIdentifier ';';
usingDeclaration: 'using' qualifiedIdentifier ';';
qualifiedIdentifier: IDENTIFIER ('.' IDENTIFIER)*;
// `global::` starts a path at the global namespace, as C#'s alias qualifier: `global::Game.Player`. `global` is
// contextual, as `scope` is: an identifier everywhere else.
globalQualifier: {CurrentToken.Text == "global"}? IDENTIFIER '::';

enumDeclaration: attrs 'enum' IDENTIFIER '{' (enumMember (',' enumMember)* ','?)? '}';
enumMember: IDENTIFIER ('=' expression)?;

typeAliasDeclaration: 'type' IDENTIFIER '=' type ';';

interfaceDeclaration: 'interface' IDENTIFIER conformanceList? '{' interfaceMethod* '}';
// A member ends in ';' as a requirement, or in a body the types that conform to its interface take (#3023).
interfaceMethod: functionModifier* returnsRef=byRef? type IDENTIFIER '(' interfaceParameters? ')' (';' | block | '=>' refBody=byRef? expression ';');
interfaceParameters: interfaceParameter (',' interfaceParameter)*;
interfaceParameter: 'ref'? type IDENTIFIER arraySize?;

unionDeclaration: 'union' IDENTIFIER typeParameterList? '(' type (',' type)* ')' conformanceList? typeParameterConstraints* ';';

conformanceList: ':' qualifiedIdentifier (',' qualifiedIdentifier)*;

structField: type IDENTIFIER arraySize? ';';

aggregateDeclaration: attrs ('struct' | 'static' 'class') IDENTIFIER typeParameterList? conformanceList? typeParameterConstraints* '{' aggregateMember* '}';
// Recover at the next declaration without interpreting a rejected type's members as top-level code.
invalidClass: attrs {NotifyErrorListeners("Use 'struct' for a value with fields or methods, or 'static class' to group functions.");}
    'class' IDENTIFIER typeParameterList? conformanceList? typeParameterConstraints* '{' aggregateMember* '}';
aggregateMember: structField | aggregateConstDeclaration | aggregateStaticField | aggregateStaticFunction | aggregateFunction;
aggregateStaticField: 'static' variableDeclarator ';';
aggregateConstDeclaration: 'static'? (constDeclaration | constArrayDeclaration);
aggregateFunction: attrs functionModifier* attrs returnsRef=byRef? type IDENTIFIER typeParameterList? '(' parameters? ')' typeParameterConstraints* (block | '=>' refBody=byRef? expression ';');
aggregateStaticFunction: attrs 'static' functionModifier* attrs returnsRef=byRef? type IDENTIFIER typeParameterList? '(' parameters? ')' typeParameterConstraints* (block | '=>' refBody=byRef? expression ';');

constDeclaration: 'const' (type IDENTIFIER | IDENTIFIER) '=' expression ';';
// A const array is read-only data the compiler places in ROM, such as `const u8 Steps[] = [1, 2, 4];`.
constArrayDeclaration: 'const' type IDENTIFIER arraySize '=' arrayInitializer ';';
letDeclaration: 'let' IDENTIFIER '=' expression ';';

// A ref local names an element or a field in place, as `ref Bolt mine = ref bolts.slots[i];`. The right side
// is parsed as an expression too, so that a missing `ref` is reported with advice instead of as a syntax error.
refLocalDeclaration: 'ref' type IDENTIFIER '=' ('ref' expression | expression) ';';

// Variable declaration with optional fixed-size array rank and inline initialization
variableDeclaration: variableDeclarator ';';
variableDeclarator: type IDENTIFIER arraySize? ('=' variableInitializer)?;
arraySize: '[' expression? ']';
variableInitializer: arrayInitializer | typedStructInitializer | structInitializer | expression;
arrayInitializer: '[' (variableInitializer (',' variableInitializer)* ','?)? ']';
typedStructInitializer: type structInitializer;
structInitializer: '{' (fieldInitializer (',' fieldInitializer)* ','?)? '}';
fieldInitializer: IDENTIFIER (':' expression)?;

// Data types
// Canonical core types only. Aliases may be handled in a higher layer if desired.
type: 'void'
    | 'u8' | 'i8' | 'u16' | 'i16' | 'bool' | 'string'
    | 'ptr' '<' type '>'
    | globalQualifier? qualifiedIdentifier typeArgumentList?
    ;

// A `const` entry is a byte-sized compile-time constant parameter, such as the capacity in
// `struct Pool<T, const N>`; its argument is an integer literal or a constant name.
typeParameterList: '<' typeParameter (',' typeParameter)* '>';
typeParameter: CONST? IDENTIFIER;
typeArgumentList: '<' typeArgument (',' typeArgument)* '>';
typeArgument: type | LITERAL;
typeParameterConstraints: 'where' IDENTIFIER ':' qualifiedIdentifier (',' qualifiedIdentifier)*;

// Attributes, as `[target("gb")]`: before a function, and before or after its `static`, `inline` or `pure`;
// an extern's come first. The lists a function writes are one list, in the order written.
attrs: attribute* ;
attribute: '[' IDENTIFIER ('(' arguments? ')')? ']' ;
functionModifier: 'inline' | 'pure';

// Extern function declaration (prototype only); `pure` states that calling it changes nothing
externFunction: attrs PURE? 'extern' type IDENTIFIER typeParameterList? '(' parameters? ')' ';' ;

// Function definition. `ref T` before its name returns storage, which its body names with `ref` (#3039).
function: attrs functionModifier* attrs returnsRef=byRef? type IDENTIFIER typeParameterList? '(' parameters? ')' typeParameterConstraints* (block | '=>' refBody=byRef? expression ';');
byRef: 'ref';

// Function parameters, separated by commas; a parameter may carry attributes, as `[tile_name] i16 tile`, which
// the language keeps as data for the SDK to read.
parameters: parameter (',' parameter)*;
parameter: receiverParameter | attrs 'ref'? type IDENTIFIER arraySize? ('=' expression)?;
receiverParameter: 'this' type IDENTIFIER;

// Code blocks, for functions, conditionals, and loops
block: '{' statement* '}';

// Statements that can appear within functions and blocks
statement: letDeclaration
          | refLocalDeclaration
          | variableDeclaration
          | constDeclaration
          | constArrayDeclaration
          | breakStatement
          | continueStatement
          | postfixMutation ';'
          | initializerAssignment
          | conditional
          | whileLoop
          | doWhileLoop
          | rangeForLoop
          | forLoop
          | switchStatement
          | expression ';'
          | block // Allows nested blocks
          | returnStatement
          ;

// Expressions
expression: assignment | switchExpression | conditionalExpression ;

assignment: lvalue assignmentOperator expression ;
// `target = T { ... };` is a statement of its own: `T {` is no expression, which would clash with `if (a == b) { ... }`.
initializerAssignment: lvalue '=' typedStructInitializer ';' ;
// `>>=` is the two tokens `>` `>=`, as `>>` is `>` `>` (generics close with `>`).
assignmentOperator: '=' | '+=' | '-=' | '*=' | '/=' | '%=' | '&=' | '|=' | '^=' | '<<=' | '>' '>=' ;
postfixMutation: lvalue postfixOperator ;
postfixOperator: '++' | '--' ;

switchExpression: conditionalExpression 'switch' '{' switchExpressionArm (',' switchExpressionArm)* ','? '}';
switchExpressionArm: switchExpressionCaseArm | switchExpressionDefaultArm;
switchExpressionCaseArm: switchCasePattern (',' switchCasePattern)* '=>' expression;
switchExpressionDefaultArm: UNDERSCORE '=>' expression;

conditionalExpression: conditionalOrExpression ('?' expression ':' expression)? ;

conditionalOrExpression: conditionalOrExpression '||' conditionalAndExpression
                       | conditionalAndExpression ;

conditionalAndExpression: conditionalAndExpression '&&' bitwiseOrExpression
                        | bitwiseOrExpression ;

bitwiseOrExpression: bitwiseOrExpression '|' bitwiseXorExpression
                   | bitwiseXorExpression ;

bitwiseXorExpression: bitwiseXorExpression '^' bitwiseAndExpression
                    | bitwiseAndExpression ;

bitwiseAndExpression: bitwiseAndExpression '&' equalityExpression
                    | equalityExpression ;

equalityExpression: equalityExpression ('==' | '!=') rangeMembershipExpression
                  | rangeMembershipExpression ;

rangeMembershipExpression: shiftExpression ('in' shiftExpression '..' shiftExpression | comparison*) ;
comparison: op=('<' | '<=' | '>' | '>=') shiftExpression ;

// Shift operations (new level between relational and additive)
shiftExpression: shiftExpression shiftOperator addExpression
               | addExpression ;
shiftOperator: '<<' | '>' '>';

addExpression: addExpression ('+' | '-') mulExpression
             | mulExpression ;

mulExpression: mulExpression ('*' | '/' | '%') unaryExpression
             | unaryExpression ;

unaryExpression: castExpression
               | ('+' | '-' | '!' | '~') unaryExpression
               | primary ;

castExpression: '(' type ')' unaryExpression;

primary: '(' expression ')'
       | sizeofExpression
       | offsetofExpression
       | countofExpression
       | callChain
       | memberAccess
       | indexExpression
       | globalQualifier? IDENTIFIER
       | LITERAL
       | INTERPOLATED_STRING ;

// The expression of a hole of interpolated text, `score` in `$"SCORE {score}"`, read from the hole's own text: all
// of it, up to the character that ends it, where an expression cut short is reported.
interpolationHole: expression (',' | ':' | '}');

sizeofExpression: 'sizeof' '(' type ')';
offsetofExpression: 'offsetof' '(' type ',' IDENTIFIER ')';
countofExpression: 'countof' '(' globalQualifier? qualifiedIdentifier ')';

qualifiedCall: globalQualifier? IDENTIFIER ownerTypeArgumentList? ('.' IDENTIFIER)+ methodTypeArgumentList? '(' arguments? ')';
indexedQualifiedCall: globalQualifier? qualifiedIdentifier '[' expression ']' ('.' IDENTIFIER)+ methodTypeArgumentList? '(' arguments? ')';
ownerTypeArgumentList: '<' typeArgument (',' typeArgument)* '>';
methodTypeArgumentList: '<' typeArgument (',' typeArgument)* '>';
memberAccess: (globalQualifier? IDENTIFIER | indexExpression) ('.' IDENTIFIER)+;

// A call, then any members of its result, as `Body().x` and `Body().IsFree()` (#3039): one rule, so the parser
// takes a call without reading past it to choose. A call's result is not indexed: an index after one is a syntax
// error that SyntaxErrorHints explains.
callChain: callHead chainLink*;
callHead: indexedQualifiedCall | qualifiedCall | functionCall;
chainLink: '.' IDENTIFIER methodTypeArgumentList? '(' arguments? ')'
         | '.' IDENTIFIER
         ;
indexExpression: globalQualifier? qualifiedIdentifier '[' expression ']';

// LValue forms for assignments (parser-only for now)
lvalue: callChain
      | memberAccess
      | indexExpression
      | globalQualifier? IDENTIFIER
      | '*' expression
      ;

// Function call
functionCall: globalQualifier? IDENTIFIER typeArgumentList? '(' arguments? ')';

// Arguments in function calls, separated by commas
arguments: argument (',' argument)*;
argument: IDENTIFIER ':' (refArgument | expression) | refArgument | expression;
refArgument: 'ref' (callChain | indexExpression | memberAccess | IDENTIFIER);

// Control structures
conditional: 'if' '(' expression ')' block ('else' (conditional | block))?;
whileLoop: 'while' '(' expression ')' block;
doWhileLoop: 'do' block 'while' '(' expression ')' ';';
rangeForLoop: 'for' '(' type IDENTIFIER 'in' expression '..' expression ')' block;
forLoop: 'for' '(' forInitializer? ';' expression? ';' forIncrement? ')' block;
forInitializer: variableDeclarator | assignment;
forIncrement: assignment | postfixMutation;
breakStatement: 'break' ';';
continueStatement: 'continue' ';';
switchStatement: 'switch' '(' expression ')' '{' switchCase+ switchDefault? '}';
switchCase: 'case' switchCasePattern (',' switchCasePattern)* block;
switchCasePattern: typePattern | expression ('..' expression)?;
typePattern: type IDENTIFIER;
switchDefault: 'default' block;

// Return statement
returnStatement: 'return' (byRef? expression)? ';';

// Tokens
// Keyword tokens (must appear before IDENTIFIER to avoid being lexed as identifiers)
VOID: 'void';
I16: 'i16';
U16: 'u16';
I8: 'i8';
U8: 'u8';
BOOL: 'bool';
PTR: 'ptr';
IF: 'if';
ELSE: 'else';
WHILE: 'while';
DO: 'do';
FOR: 'for';
IN: 'in';
RETURN: 'return';
BREAK: 'break';
CONTINUE: 'continue';
SWITCH: 'switch';
CASE: 'case';
DEFAULT: 'default';
EXTERN: 'extern';
ENUM: 'enum';
STRUCT: 'struct';
INTERFACE: 'interface';
UNION: 'union';
CLASS: 'class';
STATIC: 'static';
CONST: 'const';
LET: 'let';
INLINE: 'inline';
PURE: 'pure';
UNDERSCORE: '_';
THIS: 'this';
USING: 'using';
WHERE: 'where';

LITERAL: LITERAL_INT | LITERAL_CHAR | LITERAL_STRING  | 'true' | 'false';
LITERAL_INT: '0' [xX] [0-9a-fA-F] [0-9a-fA-F_]* INTEGER_SUFFIX?
           | '0' [bB] [01] [01_]* INTEGER_SUFFIX?
           | [0-9] [0-9_]* INTEGER_SUFFIX?
           ;
fragment INTEGER_SUFFIX: 'u8' | 'i8' | 'u16' | 'i16';
LITERAL_CHAR: '\'' . '\'';
// A backslash escapes the character after it; the parser reports an escape other than \" and \\ at its literal.
LITERAL_STRING: '"' ('\\' . | ~["\\])* '"';
// Interpolated text, as `$"SCORE {score:D6}"`: lexed as a string literal is, so a hole holds no string literal; the
// parser reads its text segments and its holes.
INTERPOLATED_STRING: '$"' ('\\' . | ~["\\])* '"';
IDENTIFIER: [a-zA-Z_][a-zA-Z_0-9]*;

// Spaces and line breaks (ignored)
WS: [ \t\r\n]+ -> skip;

// Comments (ignored). Line comments run to end of line; block comments are non-nesting.
LINE_COMMENT: '//' ~[\r\n]* -> skip;
BLOCK_COMMENT: '/*' .*? '*/' -> skip;
