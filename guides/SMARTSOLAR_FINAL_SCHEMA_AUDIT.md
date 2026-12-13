# SmartSolar — Final schema audit

Audit of the backend and its PostgreSQL schema at baseline **`eaea35b`** (latest migration `20261212150027_ReplacementPurchaseAndPackageDisclosure`),
updated 2026-12-13 after the owner's decision to remove the obsolete workflows completely. The removal is **implemented locally and rehearsed on disposable
databases only** (not committed, not deployed, nothing run on Supabase). Plan, migration order, data-loss inventory and blockers:
[`SMARTSOLAR_FINAL_SCHEMA_CLEANUP_PLAN.md`](SMARTSOLAR_FINAL_SCHEMA_CLEANUP_PLAN.md). Client handoffs:
[`SMARTSOLAR_FINAL_CLEANUP_WEB_HANDOFF.md`](SMARTSOLAR_FINAL_CLEANUP_WEB_HANDOFF.md), [`SMARTSOLAR_FINAL_CLEANUP_MOBILE_HANDOFF.md`](SMARTSOLAR_FINAL_CLEANUP_MOBILE_HANDOFF.md).

## 1. Method and evidence

| Source | What was checked |
|---|---|
| EF model | `AppDbContextModelSnapshot.cs` before and after: entity → table mapping, columns, indexes, checks, foreign keys. `dotnet ef migrations has-pending-model-changes`: none after the two new migrations |
| Migrations | 55 existing migrations unchanged; 2 new: `20261212192454_OverdueNotificationTracking` (additive), `20261212194100_FinalSchemaCleanup` (destructive) |
| Real PostgreSQL schema | Two fresh disposable PostgreSQL 17 databases: one migrated to the baseline head, one to the new head (counts in §2). A third, seeded with rows in every removed object, for the deployment rehearsal |
| Code | Every reference of the removed entities, statuses, error codes, routes and DTOs in Modules, Infrastructure and Api (build: 0 warnings, 0 errors) |
| API | Swagger of the baseline (501 operations) and of the new build (443 operations); the 58 removed operations are listed in the plan §4 |
| Web / Mobile | Latest main read-only from GitHub: Web `HuuFuoc/smart-solar` `b3e1902` (2026-12-12), Mobile `iNguyenQuocDoan/Smart-Solar-Mobile` `ee783f6` (2026-12-12) |
| Production data | **NOT VERIFIED.** Supabase was not queried. `guides/sql/final-schema-cleanup-preflight-readonly.sql` gives the counts; the destructive migration refuses to run while the guarded counts are not 0 |

Classification: ACTIVE (current business), REDUNDANT (never used / duplicated), RETIRED (removed workflow), HISTORY_ONLY (historical records only).
No table was classified from emptiness or UI absence alone; every decision cites code.

## 2. Summary (measured on the disposable databases)

| | Baseline `eaea35b` | After the cleanup | Change |
|---|---|---|---|
| Application tables | 121 | **112** | −9 |
| Columns (all tables) | 1,757 | 1,631 | −126 (−110 with the dropped tables, −17 on kept tables, +1 `contract_installment.overdue_notified_at`) |
| Indexes | 593 | 537 | −56 |
| Foreign keys | 339 | 303 | −36 |
| Check constraints | 371 | 345 | −26 |
| EF migrations | 55 | 57 | +2 |
| API operations (Swagger) | 501 | **443** | −58 (44 retired 410 stubs, 6 collections, 6 cash-receipt reads, 1 slot-offer read, 1 maintenance booking) |

Decisions: **112 KEEP · 9 REMOVED**. The 9 removed tables: `contract_collection_activity`, `contract_collection_case`, `installation_checklist_item`,
`role_permission`, `permission`, `refund_record`, `installation_slot_offer`, `maintenance_entitlement`, `cash_receipt_submission`.

## 3. Table inventory (the 121 baseline tables)

References are the main non-entity files using the entity (module/file); `-` = only the entity, configuration and `DbContext`.

| Table | Module | Entity | Class | Decision | Main code references | Notes |
|---|---|---|---|---|---|---|
| `administrative_catalog_import` | AdministrativeUnits | `AdministrativeCatalogImport` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AdministrativeCatalogImporter.cs |  |
| `administrative_commune` | AdministrativeUnits | `AdministrativeCommune` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AdministrativeCatalogImporter.cs SmartSolar.Infrastructure/AdministrativeCatalogStore.cs SmartSolar.Infrastructure/SchedulingUnitOfWork.cs |  |
| `administrative_legacy_commune_map` | AdministrativeUnits | `AdministrativeLegacyCommuneMap` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AdministrativeCatalogImporter.cs SmartSolar.Modules/AdministrativeUnitContracts.cs SmartSolar.Modules/CatalogDataset.cs |  |
| `administrative_province` | AdministrativeUnits | `AdministrativeProvince` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AdministrativeCatalogImporter.cs SmartSolar.Infrastructure/AdministrativeCatalogStore.cs SmartSolar.Modules/AdministrativeUnitContracts.cs |  |
| `after_sales_event` | AfterSales | `AfterSalesEvent` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/AfterSalesWorkflow.cs |  |
| `after_sales_notification` | AfterSales | `AfterSalesNotification` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Infrastructure/RealtimeNotificationInterceptor.cs SmartSolar.Modules/AfterSalesContracts.cs |  |
| `ai_budget_period` | KnowledgeBase | `AiBudgetPeriod` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/KnowledgeUnitOfWork.AiCost.cs SmartSolar.Modules/AiCost.cs SmartSolar.Modules/AiUsageDashboard.cs |  |
| `ai_usage_ledger` | KnowledgeBase | `AiUsageLedgerEntry` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AiUsageQueries.cs SmartSolar.Infrastructure/KnowledgeUnitOfWork.AiCost.cs SmartSolar.Modules/AiCost.cs |  |
| `auth_action_token` | Identity | `AuthActionToken` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AdminUserStore.cs SmartSolar.Infrastructure/IdentityUnitOfWork.cs SmartSolar.Modules/AdminUserHandlers.cs |  |
| `cash_receipt_submission` | Payments | `CashReceiptSubmission` | RETIRED | **REMOVED** | SmartSolar.Infrastructure/PaymentUnitOfWork.cs SmartSolar.Modules/AfterSalesEvidenceUrlHandlers.cs SmartSolar.Modules/ContractDocumentHandlers.cs | Writes retired (410); historical receipts + evidence still read (6 read operations, package payment view). Payment evidence history |
| `chat_citation` | KnowledgeBase | `ChatCitation` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/KnowledgeUnitOfWork.cs SmartSolar.Modules/ChatService.cs SmartSolar.Modules/KnowledgeContracts.cs |  |
| `chat_message` | KnowledgeBase | `ChatMessage` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/KnowledgeUnitOfWork.cs SmartSolar.Modules/ChatService.cs SmartSolar.Modules/KnowledgeContracts.cs |  |
| `chat_session` | KnowledgeBase | `ChatSession` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/KnowledgeUnitOfWork.cs SmartSolar.Modules/ChatService.cs SmartSolar.Modules/KnowledgeContracts.cs |  |
| `contract_access_audit` | CustomerContracts | `ContractAccessAudit` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/ContractUnitOfWork.PaymentPlan.cs SmartSolar.Modules/ContractDocumentHandlers.cs SmartSolar.Modules/PaymentPlanContracts.cs |  |
| `contract_collection_activity` | CustomerContracts | `ContractCollectionActivity` | RETIRED | **REMOVED** | SmartSolar.Infrastructure/ContractUnitOfWork.PaymentPlan.cs SmartSolar.Modules/CollectionHandlers.cs SmartSolar.Modules/PaymentPlanContracts.cs | Activities of collection cases (FK → contract_collection_case); removed with it |
| `contract_collection_case` | CustomerContracts | `ContractCollectionCase` | RETIRED | **REMOVED** | SmartSolar.Infrastructure/ContractUnitOfWork.PaymentPlan.cs SmartSolar.Modules/CollectionHandlers.cs SmartSolar.Modules/PaymentPlanContracts.cs | Collection workflow (contact log, negotiation, promise, escalation, legal review) — business simplified; overdue detection moves to contract_installment.overdue_notified_at |
| `contract_event` | CustomerContracts | `ContractEvent` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/ContractUnitOfWork.cs SmartSolar.Infrastructure/PaymentUnitOfWork.cs SmartSolar.Modules/ContractContracts.cs |  |
| `contract_final_document` | CustomerContracts | `ContractFinalDocument` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/ContractUnitOfWork.PaymentPlan.cs SmartSolar.Modules/ContractFinalDocuments.cs SmartSolar.Modules/PaymentPlanContracts.cs |  |
| `contract_in_app_signature` | CustomerContracts | `ContractInAppSignature` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/ContractUnitOfWork.PaymentPlan.cs SmartSolar.Modules/ContractSigningHandlers.cs SmartSolar.Modules/PaymentPlanContracts.cs |  |
| `contract_installment` | CustomerContracts | `ContractInstallment` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesReportQueries.cs SmartSolar.Infrastructure/ContractUnitOfWork.PaymentPlan.cs SmartSolar.Infrastructure/FinanceOverviewQueries.cs |  |
| `contract_service_package` | CustomerContracts | `ContractServicePackage` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Infrastructure/ContractUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs |  |
| `contract_signatory` | CustomerContracts | `ContractSignatory` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/ContractUnitOfWork.PaymentPlan.cs SmartSolar.Modules/ContractSigningHandlers.cs SmartSolar.Modules/PaymentPlanContracts.cs |  |
| `contract_signature_set` | CustomerContracts | `ContractSignatureSet` | HISTORY_ONLY | **KEEP** | SmartSolar.Infrastructure/ContractUnitOfWork.PaymentPlan.cs SmartSolar.Modules/PaperSignatureHandlers.cs SmartSolar.Modules/PaymentPlanContracts.cs | Paper signature (30/70, 2026-11-19): only contracts without the V3/V4 review lifecycle; signed history |
| `contract_signature_submission` | CustomerContracts | `ContractSignatureSubmission` | HISTORY_ONLY | **KEEP** | SmartSolar.Infrastructure/ContractUnitOfWork.cs SmartSolar.Modules/ContractContracts.cs SmartSolar.Modules/ContractHandlers.cs | Legacy official-document signature submissions (pre-30/70); signed history |
| `contract_signed_page` | CustomerContracts | `ContractSignedPage` | HISTORY_ONLY | **KEEP** | SmartSolar.Infrastructure/ContractUnitOfWork.PaymentPlan.cs SmartSolar.Modules/PaperSignatureHandlers.cs SmartSolar.Modules/PaymentPlanContracts.cs | Pages of paper signature sets; signed history |
| `contract_signing_snapshot` | CustomerContracts | `ContractSigningSnapshot` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/ContractUnitOfWork.PaymentPlan.cs SmartSolar.Modules/ContractFinalDocuments.cs SmartSolar.Modules/ContractSigningHandlers.cs |  |
| `contract_warranty_item` | Warranty | `ContractWarrantyItem` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/WarrantyUnitOfWork.cs SmartSolar.Modules/ContractSigningHandlers.cs SmartSolar.Modules/ContractSigningSnapshots.cs |  |
| `cross_zone_authorization` | Scheduling | `CrossZoneAuthorization` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/DispatchUnitOfWork.cs SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/DispatchService.cs |  |
| `customer` | - | `Customer` | ACTIVE | **KEEP** | SmartSolar.Api/AfterSalesControllers.cs SmartSolar.Api/AfterSalesRequests.cs SmartSolar.Api/ContractControllers.cs |  |
| `customer_contract` | CustomerContracts | `CustomerContract` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/ContractUnitOfWork.PaymentPlan.cs SmartSolar.Infrastructure/ContractUnitOfWork.cs SmartSolar.Infrastructure/FinanceOverviewQueries.cs |  |
| `diagnostic_fault` | Warranty | `DiagnosticFault` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/WarrantyUnitOfWork.cs SmartSolar.Modules/ContractWarrantySchedule.cs SmartSolar.Modules/WarrantyCatalogHandlers.cs |  |
| `disaster_claim` | AfterSales | `DisasterClaim` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/AfterSalesViews.cs |  |
| `dispatch_event` | Scheduling | `DispatchEvent` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/DispatchUnitOfWork.cs SmartSolar.Modules/DispatchService.cs SmartSolar.Modules/IDispatchUnitOfWork.cs |  |
| `dispatch_notification` | Scheduling | `DispatchNotification` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/RealtimeNotificationInterceptor.cs SmartSolar.Modules/DispatchService.cs |  |
| `dispatch_preferred_window` | Scheduling | `DispatchPreferredWindow` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/DispatchUnitOfWork.cs SmartSolar.Modules/AppointmentAssignmentService.cs SmartSolar.Modules/DispatchService.cs |  |
| `dispatch_proposal` | Scheduling | `DispatchProposal` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/DispatchUnitOfWork.cs SmartSolar.Modules/DispatchService.cs SmartSolar.Modules/IDispatchUnitOfWork.cs |  |
| `dispatch_request` | Scheduling | `DispatchRequest` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/DispatchUnitOfWork.cs SmartSolar.Infrastructure/RealtimeNotificationInterceptor.cs SmartSolar.Infrastructure/SchedulingUnitOfWork.cs |  |
| `equipment_pickup_item` | AfterSales | `EquipmentPickupItem` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/AfterSalesViews.cs |  |
| `equipment_pickup_receipt` | AfterSales | `EquipmentPickupReceipt` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/EquipmentPickupHandlers.cs | After-sales equipment pickup / return (not cash) |
| `file_reference` | Files | `StoredFile` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/FileStore.cs SmartSolar.Modules/ContractFinalDocuments.cs SmartSolar.Modules/FileContracts.cs |  |
| `installation_acceptance` | Installations | `InstallationAcceptance` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/InstallationUnitOfWork.cs SmartSolar.Modules/InstallationContracts.cs SmartSolar.Modules/InstallationHandlers.cs |  |
| `installation_assignment` | Installations | `InstallationAssignment` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Infrastructure/InstallationUnitOfWork.cs SmartSolar.Infrastructure/SchedulingUnitOfWork.cs |  |
| `installation_checklist_item` | Installations | `InstallationChecklistItem` | RETIRED | **REMOVED** | SmartSolar.Infrastructure/InstallationUnitOfWork.cs SmartSolar.Modules/InstallationContracts.cs | Legal-document checklist retired 2026-12-12; only entity/config/UoW and history-asserting tests reference it |
| `installation_equipment_substitution` | Installations | `EquipmentSubstitution` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/InstallationUnitOfWork.cs SmartSolar.Modules/InstallationContracts.cs SmartSolar.Modules/InstallationEquipmentHandlers.cs |  |
| `installation_equipment_substitution_item` | Installations | `EquipmentSubstitutionItem` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/InstallationUnitOfWork.cs SmartSolar.Modules/InstallationContracts.cs SmartSolar.Modules/InstallationEquipmentHandlers.cs |  |
| `installation_event` | Installations | `InstallationEvent` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/InstallationUnitOfWork.cs SmartSolar.Modules/InstallationContracts.cs SmartSolar.Modules/InstallationHandlers.cs |  |
| `installation_evidence` | Installations | `InstallationEvidence` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/InstallationUnitOfWork.cs SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/FilePolicies.cs |  |
| `installation_material_usage` | Installations | `InstallationMaterialUsage` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/InstallationUnitOfWork.cs SmartSolar.Modules/InstallationContracts.cs SmartSolar.Modules/InstallationMaterialHandlers.cs |  |
| `installation_project` | Installations | `InstallationProject` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesReportQueries.cs SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Infrastructure/InstallationUnitOfWork.cs |  |
| `installation_request_key` | Installations | `InstallationRequestKey` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/InstallationUnitOfWork.cs SmartSolar.Modules/InstallationContracts.cs SmartSolar.Modules/InstallationHandlers.cs |  |
| `installation_schedule_proposal` | Installations | `InstallationScheduleProposal` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/InstallationUnitOfWork.cs SmartSolar.Modules/InstallationContracts.cs SmartSolar.Modules/InstallationScheduleHandlers.cs |  |
| `installation_slot_offer` | Installations | `InstallationSlotOffer` | RETIRED | **REMOVED** | SmartSolar.Infrastructure/InstallationUnitOfWork.cs SmartSolar.Modules/InstallationContracts.cs SmartSolar.Modules/InstallationScheduleHandlers.cs | Slot-offer flow retired 2026-11-18 (410 routes); still read: schedule handler closes OPEN offers, admin overview counts them. Remove after OPEN rows = 0 |
| `installed_asset` | Installations | `InstalledAsset` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Infrastructure/InstallationUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs |  |
| `iot_device` | IotMonitoring | `IotDevice` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/IotMonitoringUnitOfWork.cs SmartSolar.Modules/IotContracts.cs SmartSolar.Modules/IotDeviceHandlers.cs |  |
| `iot_device_binding` | IotMonitoring | `IotDeviceBinding` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/IotMonitoringUnitOfWork.cs SmartSolar.Modules/IotBindingHandlers.cs SmartSolar.Modules/IotContracts.cs |  |
| `iot_telemetry_reading` | IotMonitoring | `IotTelemetryReading` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/IotMonitoringUnitOfWork.cs SmartSolar.Modules/IotContracts.cs SmartSolar.Modules/IotTelemetryHandlers.cs |  |
| `knowledge_document` | KnowledgeBase | `KnowledgeDocument` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/KnowledgeUnitOfWork.cs SmartSolar.Modules/FilePolicies.cs SmartSolar.Modules/KnowledgeContracts.cs |  |
| `knowledge_document_audience_change` | KnowledgeBase | `KnowledgeDocumentAudienceChange` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/KnowledgeUnitOfWork.cs SmartSolar.Modules/KnowledgeContracts.cs |  |
| `knowledge_document_version` | KnowledgeBase | `KnowledgeDocumentVersion` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/KnowledgeUnitOfWork.cs SmartSolar.Modules/KnowledgeContracts.cs SmartSolar.Modules/KnowledgeDocumentHandlers.cs |  |
| `knowledge_ingestion_job` | KnowledgeBase | `KnowledgeIngestionJob` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/KnowledgeUnitOfWork.cs SmartSolar.Modules/KnowledgeContracts.cs SmartSolar.Modules/KnowledgeDocumentHandlers.cs |  |
| `knowledge_publication_approval` | KnowledgeBase | `KnowledgePublicationApproval` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/KnowledgeUnitOfWork.cs SmartSolar.Modules/KnowledgeContracts.cs SmartSolar.Modules/KnowledgeDocumentHandlers.cs |  |
| `maintenance_entitlement` | AfterSales | `MaintenanceEntitlement` | RETIRED | **REMOVED** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/ServiceCustomerHandlers.cs | Periodic maintenance is still implemented (purchase, entitlements, booking, one-time maintenance; FE uses it). Owner decision whether the business is discontinued |
| `onsite_survey_amendment` | OnSiteSurveys | `OnSiteSurveyAmendment` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/OnSiteSurveyUnitOfWork.cs SmartSolar.Modules/OnSiteSurveyContracts.cs SmartSolar.Modules/OnSiteSurveyHandlers.cs |  |
| `onsite_survey_attachment` | OnSiteSurveys | `OnSiteSurveyAttachment` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/OnSiteSurveyUnitOfWork.cs SmartSolar.Modules/OnSiteSurveyContracts.cs SmartSolar.Modules/OnSiteSurveyHandlers.cs |  |
| `onsite_survey_obstacle` | OnSiteSurveys | `OnSiteSurveyObstacle` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/OnSiteSurveyUnitOfWork.cs SmartSolar.Modules/OnSiteSurveyContracts.cs SmartSolar.Modules/OnSiteSurveyHandlers.cs |  |
| `onsite_survey_report` | OnSiteSurveys | `OnSiteSurveyReport` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/OnSiteSurveyUnitOfWork.cs SmartSolar.Modules/OnSiteSurveyContracts.cs SmartSolar.Modules/OnSiteSurveyHandlers.cs |  |
| `operational_zone` | Scheduling | `OperationalZone` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/ISchedulingUnitOfWork.cs SmartSolar.Modules/ZoneHandlers.cs |  |
| `operational_zone_commune` | Scheduling | `OperationalZoneCommune` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/ISchedulingUnitOfWork.cs SmartSolar.Modules/ZoneHandlers.cs |  |
| `password_reset_dispatch` | Identity | `PasswordResetDispatch` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AdminUserStore.cs SmartSolar.Infrastructure/AuthLinkEmailDelivery.cs SmartSolar.Infrastructure/IdentityUnitOfWork.cs |  |
| `payment_attempt` | Payments | `PaymentAttempt` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Infrastructure/PaymentUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs |  |
| `payment_attempt_item` | Payments | `PaymentAttemptItem` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/PaymentUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/AfterSalesPaymentSettlement.cs |  |
| `payment_event` | Payments | `PaymentEvent` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/PaymentUnitOfWork.cs SmartSolar.Modules/PaymentContracts.cs SmartSolar.Modules/PaymentService.cs |  |
| `payment_webhook_event` | Payments | `PaymentWebhookEvent` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/PaymentUnitOfWork.cs SmartSolar.Modules/PaymentContracts.cs SmartSolar.Modules/PaymentService.cs |  |
| `permission` | Identity | `Permission` | REDUNDANT | **REMOVED** | SmartSolar.Modules/Permission.cs SmartSolar.Modules/RolePermission.cs | Seeded in InitialCreate, never read: authorization uses role codes (ClaimTypes.Role) |
| `pre_survey` | PreSurvey | `PreSurvey` | ACTIVE | **KEEP** | SmartSolar.Api/CreateCustomerProfileRequest.cs SmartSolar.Api/CreatePropertySiteRequest.cs SmartSolar.Api/CustomersController.cs |  |
| `product` | Catalog | `Product` | ACTIVE | **KEEP** | SmartSolar.Api/AdminProductsController.cs SmartSolar.Api/RateLimitingExtensions.cs SmartSolar.Infrastructure/CatalogUnitOfWork.cs |  |
| `product_image` | Catalog | `ProductImage` | ACTIVE | **KEEP** | SmartSolar.Api/AdminProductsController.cs SmartSolar.Infrastructure/ProductImageUnitOfWork.cs SmartSolar.Modules/CreateProductHandler.cs |  |
| `property_site` | PreSurvey | `PropertySite` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/PreSurveyUnitOfWork.cs SmartSolar.Infrastructure/QuotationUnitOfWork.cs SmartSolar.Infrastructure/SchedulingUnitOfWork.cs |  |
| `quotation` | Quotations | `Quotation` | ACTIVE | **KEEP** | SmartSolar.Api/KnowledgeBaseModuleExtensions.cs SmartSolar.Infrastructure/QuotationUnitOfWork.cs SmartSolar.Modules/AfterSalesViews.cs |  |
| `quotation_event` | Quotations | `QuotationEvent` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/QuotationUnitOfWork.cs SmartSolar.Modules/QuotationContracts.cs SmartSolar.Modules/QuotationHandlers.cs |  |
| `quotation_line` | Quotations | `QuotationLine` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/QuotationUnitOfWork.cs SmartSolar.Modules/QuotationAutomaticGeneration.cs SmartSolar.Modules/QuotationContracts.cs |  |
| `quotation_service_package` | Quotations | `QuotationServicePackage` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/QuotationUnitOfWork.cs SmartSolar.Modules/ContractContracts.cs SmartSolar.Modules/QuotationContracts.cs |  |
| `rag_configuration` | KnowledgeBase | `RagConfiguration` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/KnowledgeUnitOfWork.cs SmartSolar.Modules/KnowledgeContracts.cs SmartSolar.Modules/RagConfiguration.cs |  |
| `rag_usage_daily` | KnowledgeBase | `RagUsageDaily` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/KnowledgeUnitOfWork.cs |  |
| `rag_usage_reservation` | KnowledgeBase | `RagUsageReservation` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/KnowledgeUnitOfWork.AiCost.cs SmartSolar.Infrastructure/KnowledgeUnitOfWork.cs |  |
| `refresh_token` | Identity | `RefreshToken` | ACTIVE | **KEEP** | SmartSolar.Api/AuthController.cs SmartSolar.Api/AuthRequests.cs SmartSolar.Infrastructure/IdentityUnitOfWork.cs |  |
| `refund_record` | AfterSales | `RefundRecord` | HISTORY_ONLY | **REMOVED** | - | No code reads or writes it since 2026-12-12 (unapplied money copied to unapplied_payment). Financial history: drop only after export + owner approval |
| `role` | Identity | `Role` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AdminUserStore.cs SmartSolar.Infrastructure/AfterSalesReportQueries.cs SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs |  |
| `role_permission` | Identity | `RolePermission` | REDUNDANT | **REMOVED** | SmartSolar.Modules/Permission.cs SmartSolar.Modules/Role.cs SmartSolar.Modules/RolePermission.cs | Join permission↔role, never read (Role.RolePermissions navigation only) |
| `sales_task` | AfterSales | `SalesTask` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/AfterSalesSweepService.cs |  |
| `scheduling_notification` | Scheduling | `SchedulingNotification` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/RealtimeNotificationInterceptor.cs SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/AppointmentHistory.cs |  |
| `selected_simulation` | SolarSimulation | `SelectedSimulation` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/PreSurveyUnitOfWork.cs SmartSolar.Infrastructure/SolarSimulationUnitOfWork.cs SmartSolar.Modules/ISchedulingUnitOfWork.cs |  |
| `service_coverage_allocation` | AfterSales | `ServiceCoverageAllocation` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/EquipmentPickupHandlers.cs |  |
| `service_evidence` | AfterSales | `ServiceEvidence` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/AfterSalesEvidenceUrlHandlers.cs |  |
| `service_item` | AfterSales | `ServiceItem` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/AfterSalesViews.cs |  |
| `service_item_fact_confirmation` | AfterSales | `ServiceItemFactConfirmation` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/WarrantyDiagnosis.cs |  |
| `service_package` | AfterSales | `ServicePackage` | ACTIVE | **KEEP** | SmartSolar.Api/PaymentControllers.cs SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs |  |
| `service_package_disclosure_acknowledgement` | AfterSales | `PackageDisclosureAcknowledgement` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/PackageDisclosures.cs |  |
| `service_quotation` | AfterSales | `ServiceQuotation` | ACTIVE | **KEEP** | SmartSolar.Api/PaymentControllers.cs SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs |  |
| `service_request` | AfterSales | `ServiceRequest` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Infrastructure/RealtimeNotificationInterceptor.cs SmartSolar.Modules/AfterSalesContracts.cs |  |
| `service_subscription` | AfterSales | `ServiceSubscription` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Infrastructure/RealtimeNotificationInterceptor.cs SmartSolar.Modules/AfterSalesContracts.cs |  |
| `service_visit` | AfterSales | `ServiceVisit` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/EquipmentPickupHandlers.cs |  |
| `survey_request` | PreSurvey | `SurveyRequest` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/PreSurveyUnitOfWork.cs SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Infrastructure/SolarSimulationUnitOfWork.cs |  |
| `survey_request_event` | PreSurvey | `SurveyRequestEvent` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/QuotationUnitOfWork.cs SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/ISchedulingUnitOfWork.cs |  |
| `system_setting` | SystemSettings | `SystemSetting` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/SystemSettingsUnitOfWork.cs SmartSolar.Modules/SchedulingPolicyDefinitions.cs SmartSolar.Modules/SchedulingPolicyProvider.cs |  |
| `system_setting_revision` | SystemSettings | `SystemSettingRevision` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/SystemSettingsUnitOfWork.cs SmartSolar.Modules/SchedulingPolicyProvider.cs SmartSolar.Modules/SystemSettingsService.cs |  |
| `system_settings_version` | SystemSettings | `SystemSettingsVersion` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/SystemSettingsUnitOfWork.cs SmartSolar.Modules/SchedulingPolicyProvider.cs SmartSolar.Modules/SystemSettingsService.cs |  |
| `technician_appointment` | Scheduling | `TechnicianAppointment` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/AppointmentAssignmentService.cs SmartSolar.Modules/AppointmentHistory.cs |  |
| `technician_appointment_event` | Scheduling | `TechnicianAppointmentEvent` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/AppointmentHistory.cs SmartSolar.Modules/ISchedulingUnitOfWork.cs |  |
| `technician_profile` | Scheduling | `TechnicianProfile` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/AdminTechnicianHandlers.cs SmartSolar.Modules/ISchedulingUnitOfWork.cs |  |
| `technician_schedule_conflict` | Scheduling | `TechnicianScheduleConflict` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/AppointmentAssignmentService.cs SmartSolar.Modules/ISchedulingUnitOfWork.cs |  |
| `technician_unavailable_period` | Scheduling | `TechnicianUnavailablePeriod` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/AdminTechnicianHandlers.cs SmartSolar.Modules/ISchedulingUnitOfWork.cs |  |
| `technician_working_period` | Scheduling | `TechnicianWorkingPeriod` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/AdminTechnicianHandlers.cs SmartSolar.Modules/ISchedulingUnitOfWork.cs |  |
| `technician_zone_membership` | Scheduling | `TechnicianZoneMembership` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/SchedulingUnitOfWork.cs SmartSolar.Modules/AdminTechnicianHandlers.cs SmartSolar.Modules/ISchedulingUnitOfWork.cs |  |
| `unapplied_payment` | Payments | `UnappliedPayment` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/AfterSalesPaymentSettlement.cs | Read-only unapplied money ledger (no refunds) |
| `user_account` | Identity | `UserAccount` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AdminUserStore.cs SmartSolar.Infrastructure/IdentityUnitOfWork.cs SmartSolar.Infrastructure/JwtAccessTokenService.cs |  |
| `user_account_audit` | Identity | `UserAccountAuditEntry` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AdminUserStore.cs SmartSolar.Modules/AdminUserHandlers.cs SmartSolar.Modules/IAdminUserStore.cs |  |
| `user_role` | Identity | `UserRole` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AdminUserStore.cs SmartSolar.Infrastructure/AiUsageQueries.cs SmartSolar.Infrastructure/IdentityUnitOfWork.cs |  |
| `warranty_option` | AfterSales | `WarrantyOption` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/AfterSalesUnitOfWork.cs SmartSolar.Modules/AfterSalesContracts.cs SmartSolar.Modules/AfterSalesViews.cs |  |
| `warranty_policy` | Warranty | `WarrantyPolicy` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/WarrantyUnitOfWork.cs SmartSolar.Modules/BusinessV3Readiness.cs SmartSolar.Modules/ContractWarrantySchedule.cs |  |
| `warranty_policy_fault` | Warranty | `WarrantyPolicyFault` | ACTIVE | **KEEP** | SmartSolar.Infrastructure/WarrantyUnitOfWork.cs SmartSolar.Modules/ContractWarrantySchedule.cs SmartSolar.Modules/WarrantyCatalogHandlers.cs |  |

## 4. Findings and what was done

| Area | Finding | Done |
|---|---|---|
| Collections | `contract_collection_case` was the only guard against notifying an overdue installment twice | Replaced by `contract_installment.overdue_notified_at` (atomic conditional UPDATE in the notification transaction), back-filled from the earliest case in both migrations. Collection handlers, controller (6 routes), DTOs, statuses, error codes, `COLLECTION_EVIDENCE` upload policy and the 3 finance-overview case buckets removed; `overdueInstallments` / `overdueCustomersNotified` added |
| Refunds | `refund_record` written by nothing since 2026-12-12; PENDING "received but not applied" rows were already carried to `unapplied_payment` | Table, entity and 3 retired routes removed. Every row is copied into `after_sales_event` (`REFUND_RECORD_ARCHIVED`, full JSON) before the drop; `unapplied_payment.legacy_refund_record_id` kept for traceability (no FK) |
| Cash receipts | Accepted receipts already copied number / photo / confirmer onto `payment_attempt`; the collecting technician, collection time and rejected / withdrawn receipts existed only in the receipt table | Table, entity, 5 write stubs and 6 read routes removed; the "receipt under review" checks in installment / after-sales / package flows removed (no payment can stay blocked). Every receipt is copied into `payment_event` (`CASH_RECEIPT_ARCHIVED`) of its attempt |
| Slot offers | Retired 2026-11-18; OPEN offers hold no capacity and block nothing | Table, entity, technician list route and the open-offer withdrawal / count removed. Availability (`GET …/installation-availability`) kept |
| Periodic maintenance | Still sold and bookable at the baseline | Discontinued: `maintenance_entitlement`, entitlement generation, booking, visit notices, Sales follow-ups, visit expiry, delay extension, 2 settings, the `active_maintenance_subscriptions` metric, MAINTENANCE package creation / sale / cart choice and the request / task links removed. Historical packages, terms, contract snapshots (`visit_months`) and request / task kinds kept. Migration deactivates MAINTENANCE packages. **ONE_TIME_MAINTENANCE (paid, single) kept** |
| Installation | 15 retired readiness / safety / conditions / permits columns and the checklist table | Removed with their checks, FKs and indexes; decided checklist items copied into `installation_event` |
| Permissions | `permission` / `role_permission` never read; authorization uses role codes | Removed; `role`, `user_role`, JWT role claims and policies unchanged |
| Retired API | 44 routes answering 410 | Removed with their helpers, rate-limit policy, DTOs and 2 dead error mappings. The legacy Sales-quotation handler methods behind them stay (used by test fixtures only; see plan §10) |
| Indexes | `ix_knowledge_document_status` is a plain prefix of `ix_knowledge_document_status_audience` | Dropped. `ix_payment_attempt_item_attempt` is **not** redundant (the covering composites are partial): kept (correction of the first audit) |

## 5. Workflows that must not break

Pre-survey and simulation, survey scheduling and dispatch, on-site assessment and quotation, contract signing and 30 % deposit, installation and
customer acceptance, 70 % balance (72 h deadline, overdue notice, `paid_late`), direct technician cash and PayOS, warranty and paid repair, free and paid
equipment replacement, disaster insurance and warranty extension, off-site package disclosure, dashboards, role authorization, SignalR, IoT and RAG.
Verification results: plan §8.

## 6. Status

Implemented and verified locally (build, EF check, migration rehearsal with the old and new API, startup, Swagger, tests). **Not** committed, deployed or
run against Supabase; the production counts are NOT VERIFIED.

## Final table inventory (2026-12-14, after 20261213184650_FinalBusinessAndSchemaConsolidation)

Before: 112 application tables. After: 110 (+ `__EFMigrationsHistory`). Method: EF model snapshot, configurations, production references (entity used outside configurations / migrations), writers (`new Entity`), routes and the Web / Mobile clients (2026-12-13).

| Classification | Tables |
|---|---|
| RETIRED — removed by this migration | `administrative_legacy_commune_map` (pre-2025 conversion table of the removed legacy lookup), `administrative_catalog_import` (import history; the importer is idempotent from the data) |
| RETIRED — already removed by `20261212194100_FinalSchemaCleanup` (verified absent from the model; only `ForeignKeyNormalizationCatalog` names them, for replaying historical migrations) | `role_permission`, `permission`, `contract_collection_case`, `contract_collection_activity`, `cash_receipt_submission`, `refund_record`, `installation_checklist_item`, `installation_slot_offer`, `maintenance_entitlement` |
| HISTORY_ONLY — kept (legitimate historical reads) | `installation_equipment_substitution` — pre-2026-12-14 substitution approvals; read as audit history, superseded on asset changes, never created; `installation_equipment_substitution_item` — items of those historical approvals; `knowledge_document_audience_change` — audit of audience changes made before the audience routes were removed; read only |
| ACTIVE for legacy / in-flight contracts — kept | `contract_signature_set` — paper-signature sets of deposit-first / legacy contracts still in flight; `contract_signed_page` — photographed signed pages (signed documents, never deleted); `contract_signature_submission` — previous-flow (full-payment) contract signature submissions; signed-document history |
| ACTIVE (104) | `administrative_commune`, `administrative_province`, `after_sales_event`, `after_sales_notification`, `ai_budget_period`, `ai_usage_ledger`, `auth_action_token`, `chat_citation`, `chat_message`, `chat_session`, `contract_access_audit`, `contract_event`, `contract_final_document`, `contract_in_app_signature`, `contract_installment`, `contract_service_package`, `contract_signatory`, `contract_signing_snapshot`, `contract_warranty_item`, `cross_zone_authorization`, `customer`, `customer_contract`, `diagnostic_fault`, `disaster_claim`, `dispatch_event`, `dispatch_notification`, `dispatch_preferred_window`, `dispatch_proposal`, `dispatch_request`, `equipment_pickup_item`, `equipment_pickup_receipt`, `file_reference`, `installation_acceptance`, `installation_assignment`, `installation_event`, `installation_evidence`, `installation_material_usage`, `installation_project`, `installation_request_key`, `installation_schedule_proposal`, `installed_asset`, `iot_device`, `iot_device_binding`, `iot_telemetry_reading`, `knowledge_document`, `knowledge_document_version`, `knowledge_ingestion_job`, `knowledge_publication_approval`, `onsite_survey_amendment`, `onsite_survey_attachment`, `onsite_survey_obstacle`, `onsite_survey_report`, `operational_zone`, `operational_zone_commune`, `password_reset_dispatch`, `payment_attempt`, `payment_attempt_item`, `payment_event`, `payment_webhook_event`, `pre_survey`, `product`, `product_image`, `property_site`, `quotation`, `quotation_event`, `quotation_line`, `quotation_service_package`, `rag_configuration`, `rag_usage_daily`, `rag_usage_reservation`, `refresh_token`, `role`, `sales_task`, `scheduling_notification`, `selected_simulation`, `service_coverage_allocation`, `service_evidence`, `service_item`, `service_item_fact_confirmation`, `service_package`, `service_package_disclosure_acknowledgement`, `service_quotation`, `service_request`, `service_subscription`, `service_visit`, `survey_request`, `survey_request_event`, `system_setting`, `system_setting_revision`, `system_settings_version`, `technician_appointment`, `technician_appointment_event`, `technician_profile`, `technician_schedule_conflict`, `technician_unavailable_period`, `technician_working_period`, `technician_zone_membership`, `unapplied_payment`, `user_account`, `user_account_audit`, `user_role`, `warranty_option`, `warranty_policy`, `warranty_policy_fault` |
| REDUNDANT | none proven |

Retained on purpose (not removable on the evidence): `service_item_fact_confirmation` (optional recorded facts are still applied when negative); `disaster_claim` approval / reconsideration columns (`decided_by_user_id`, `decided_at`, `reconsideration_*`, `first_decision_reason`: historical Manager decisions and the reconsideration of historically rejected claims; automatic decisions store `decided_by_user_id = NULL`); quotation pricing approval (stored only as `quotation_event` rows, no columns); trigger `trg_survey_request_fill_property_site` (rolling-deploy compatibility for API builds older than 2026-11-17 — removable only once no such build can serve the shared database, which cannot be verified here); payment-plan guard triggers (active).
