namespace RetroSharp.Core;

/// <summary>The code of each diagnostic the compiler reports; a phase that reports a new error adds its code here.</summary>
public static class DiagnosticCodes
{
    public const string SyntaxError = "RS1001";
    public const string UnsupportedManagedObjectForm = "RS1002";
    public const string ConstraintWithoutTypeParameter = "RS1003";
    public const string StaticClassInstanceMember = "RS1004";
    public const string RefLocalNotAlias = "RS1005";
    public const string DuplicateSwitchDefault = "RS1006";
    public const string CompoundTargetHasEffects = "RS1008";
    public const string DuplicateTypeDeclaration = "RS1009";
    public const string MissingMain = "RS1010";
    public const string DuplicateMember = "RS1011";
    public const string CompiledNameCollision = "RS1012";
    public const string DeclarationHidesNamespace = "RS1013";
    public const string ReservedName = "RS1014";
    public const string DuplicateParameter = "RS1015";
    public const string EntryTakesParameters = "RS1016";

    // The language frontend's own rules (#2478): a block of its own, so concurrent phases do not collide.
    public const string ReservedFunctionName = "RS1100";
    public const string ZeroFormMisuse = "RS1101";
    public const string ZeroIndexNotStable = "RS1102";
    public const string StorageCannotBeCleared = "RS1103";
    public const string StructCopyMismatch = "RS1104";
    public const string StructCopyNestedField = "RS1105";
    public const string StructInitializerTarget = "RS1106";
    public const string InvalidStructInitializer = "RS1107";
    public const string IndexTypeNotInferable = "RS1108";
    public const string ArgumentNotStorableFirst = "RS1109";
    public const string ArgumentEvaluationOrder = "RS1110";
    public const string InlineValueHelperContract = "RS1111";
    public const string InlineValueHelperCycle = "RS1112";
    public const string InlineValueHelperPlacement = "RS1114";
    public const string DroppedValueNotStatement = "RS1115";
    public const string LocalAlreadyDeclared = "RS1116";
    public const string EmptySwitch = "RS1118";
    public const string InvalidSwitchExpression = "RS1119";
    public const string GlobalNameHidden = "RS1120";
    public const string StaticInterfaceViolation = "RS1121";
    public const string FunctionContractViolation = "RS1122";
    public const string FixedAggregateRefViolation = "RS1123";
    public const string TypeAliasViolation = "RS1124";
    public const string ConstantNotLiteral = "RS1125";
    public const string ConstantOperandOutOfRules = "RS1126";
    public const string JumpOutsideLoop = "RS1127";
    public const string RecursiveFunction = "RS1128";
    public const string StructArrayTooLarge = "RS1129";
    public const string ArrayInitializerTooLong = "RS1130";
    public const string CannotInferLetType = "RS1131";
    public const string MixedWordValues = "RS1132";
    public const string BoolConversion = "RS1133";
    public const string ConstantOutOfRange = "RS1134";
    public const string EnumConversion = "RS1135";
    public const string ArrayIndexOutOfRange = "RS1136";
    public const string ConstArrayReadInOwnIndex = "RS1137";
    public const string WholeArrayUse = "RS1138";
    public const string ConstArrayWrite = "RS1139";
    public const string ConstArrayDeclaration = "RS1140";
    public const string UnionProjectionViolation = "RS1141";
    public const string UnresolvedStaticCall = "RS1142";
    public const string StringUse = "RS1143";
    public const string ValueMayNotFit = "RS1144";
    public const string RefReturnTarget = "RS1145";
    public const string CallResultNotStorage = "RS1146";

    // Interpolated text and the text sinks that take it (#1224).
    public const string InterpolatedText = "RS1147";
    public const string TextSinkDeclaration = "RS1148";

    // A struct, class or union value where a number or a bool is needed (#3774).
    public const string AggregateOperand = "RS1149";

    // A value that is no statement, and storage of a static class type (#3810, #3277).
    public const string ValueStatement = "RS1150";
    public const string StaticClassStorage = "RS1151";
    public const string StructElementLayout = "RS1152";

    // Constant folding, fixed unions and static classes (#2479).
    public const string ConstantWrite = "RS1200";
    public const string EnumValueRange = "RS1201";
    public const string ConstantNotComputable = "RS1202";
    public const string RecursiveStructure = "RS1203";
    public const string DuplicateConstant = "RS1204";
    public const string CallArgumentMismatch = "RS1205";
    public const string FixedUnionLayout = "RS1206";
    public const string FixedUnionPattern = "RS1207";
    public const string FixedUnionConversion = "RS1208";
    public const string FixedUnionAccess = "RS1209";

    // Generic specialization (#2512).
    public const string GenericDeclaration = "RS1300";
    public const string GenericTypeUse = "RS1301";
    public const string GenericTypeArgument = "RS1302";
    public const string GenericCall = "RS1303";
    public const string GenericRecursion = "RS1304";

    // SDK frontend: resource binder, in-place capture and undeclared calls (#2480).
    public const string ResourceDeclaration = "RS1400";
    public const string ResourceFactoryArguments = "RS1401";
    public const string ResourceSymbolUse = "RS1402";
    public const string InPlaceCapture = "RS1403";
    public const string UndeclaredCall = "RS1404";

    // Static interface lowering (#2515).
    public const string InterfaceValueUse = "RS1500";
    public const string InterfaceReceiverCall = "RS1501";
    public const string StaticInterfaceSpecialization = "RS1502";
    public const string ReceiverMethodDeclaration = "RS1503";

    // SDK call readers and collectors (#2516).
    public const string SdkArgumentForm = "RS1600";
    public const string SdkArgumentNotConstant = "RS1601";
    public const string SdkArgumentOutOfRange = "RS1602";

    // RS1603 to RS1605 and RS2002, RS2003, RS2011 to RS2014 are an SDK library's own, which its compile-time assembly declares
    // with the diagnostics it reports: no other code takes them.

    // SDK operation validators (#2481).
    public const string SdkOperationTarget = "RS1700";

    // Code generation of the targets (#2482): errors of the author's program that only a target meets.
    public const string TargetVariantMissing = "RS1800";
    public const string TargetCapacityExceeded = "RS1801";
    public const string TargetLinkError = "RS1802";

    // Errors a plugin raises about the author's code (#2483): an analyzer's report, a generated document, an extension point.
    public const string PluginSourceError = "RS1900";

    // Warnings (#2485): a block of their own. A kind of warning has one code, wherever a target reports it.
    public const string CostlyConstruct = "RS2000";
    public const string PluginWarning = "RS2001";
    public const string TileAnimationTooShort = "RS2004";
    public const string CapacityNearLimit = "RS2005";
    public const string AssetLimitation = "RS2006";
    public const string AudioTranscoded = "RS2007";
    public const string SlowBankedLookup = "RS2009";

    // Errors of the author's project manifest (#2484): a block of their own. The location is the manifest.
    public const string ProjectManifestInvalid = "RS3000";
    public const string ProjectFieldInvalid = "RS3001";
    public const string ProjectFileNotFound = "RS3002";
    public const string ProjectDeclaredTwice = "RS3003";
    public const string ProjectDependencyRejected = "RS3004";

    // Remaining language-frontend and parser rules (#2548).
    public const string TargetConstructUnsupported = "RS3100";
    public const string VariableOutOfScope = "RS3101";
    public const string ImmutableLocalWrite = "RS3102";
    public const string ExternIntrinsicDeclaration = "RS3103";
    public const string ExternIntrinsicCall = "RS3104";
    public const string ProvidedTypeName = "RS3105";
    public const string UndeclaredVariable = "RS3106";
    public const string InvalidLocalInitializer = "RS3107";

    // Errors of resource importers (#2546): the location is the resource file, at the line when the format is text.
    public const string ResourceFileInvalid = "RS3300";
    public const string ResourceContentInvalid = "RS3301";
    public const string ResourceLimitExceeded = "RS3302";

    // Errors of the SDK libraries and packages a build composes, at the import or the manifest value.
    public const string SdkLibraryManifestInvalid = "RS3400";
    public const string SdkFileNotFound = "RS3401";
    public const string SdkTargetUnsupported = "RS3402";
    public const string SdkPackageMetadataInvalid = "RS3403";
    public const string SdkCompositionConflict = "RS3404";

    // Errors of the NuGet packages a project restores (#3542): one code per repair. The location is the lock, the project
    // manifest or the package descriptor that holds the value, else the cached file as a whole.
    public const string SdkLockInvalid = "RS3405";
    public const string SdkPackageCacheInvalid = "RS3406";
    public const string SdkPackageContentRejected = "RS3407";
    public const string SdkRestoreFailed = "RS3408";
    public const string SdkUnknownImport = "RS3410";
}
