namespace InvoiceValidation.Domain.Enums;

public enum UserRole { Operator, Controller, Administrator }
public enum DocumentType { Invoice, CreditNote }
public enum InvoiceVersionSource { Recognition, ManualCorrection }
public enum FieldState { Missing, Unrecognized, InvalidFormat, Available, ConfirmedAbsent, Confirmed }
public enum JobType { Recognition, Revalidation }
public enum RuleOutcome { Unknown, Pass, Fail, NotApplicable }
public enum ValidationSeverity { Information, Warning, Error }
public enum ValidationStatus { NeedsCorrection, InsufficientData, DuplicateReview, Warnings, Passed }
public enum DuplicateDecision { Pending, Confirmed, Dismissed }
