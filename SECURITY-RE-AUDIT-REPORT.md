# 🛡️ SECURITY RE-AUDIT REPORT (AUDIT RUN 2)
**Project:** SMS-Website (Sparepart Management System & IM Digital)  
**Lead Auditor:** Senior Application Security Engineer  
**Methodology:** Cloudflare Security Audit Standard (Source-First & Bounded Local Verification)  
**Date of Re-Audit:** 26 November 2026  
**Audit Target Revision:** Local Workspace (`net10.0` / Post-Batch 1 Remediation)  
**Overall Readiness Verdict:** 🛑 **NOT READY FOR PRODUCTION** (Critical fixes verified; High severity vulnerabilities remain active)

---

## 1. Executive Summary

A second comprehensive security assessment (Re-Audit) of the **SMS-Website** application was conducted following the implementation of the Batch 1 security remediation. This audit evaluated the entire codebase to:
1. Re-examine the application architecture and attack surfaces.
2. Formally verify the effectiveness of remediations applied to previously confirmed vulnerabilities.
3. Check for security regressions or new vulnerabilities introduced by remediation code.
4. Re-evaluate remaining unresolved vulnerabilities and runtime validation items.
5. Provide a definitive, evidence-backed security readiness determination for production deployment.

### Key Assessment Findings
* **Batch 1 Remediations Verified & Effective:** The two **Critical** severity vulnerabilities—unauthenticated administrative document deletion/manipulation in `ImController` (**SMS-VULN-001**) and digital signature authorization bypass/non-repudiation failure (**SMS-VULN-002**)—have been **completely and cleanly resolved**. Automated regression tests confirmed 100% rejection of unauthorized calls, impersonation attempts, and header/parameter spoofing.
* **No Remediation Regressions:** The changes applied during Batch 1 introduced zero compiler warnings, zero build errors, and zero new authorization or injection vulnerabilities. Existing authorized administrative workflows remain fully operational.
* **Active High & Medium Risks Persist:** Because remediation proceeded strictly in authorized batches, **5 High Severity** vulnerabilities (Stored XSS in Dashboard, Plaintext SMTP credentials, Permissive CORS with credentials, Broken authorization on inventory transactions, and SSRF in SMTP testing) and **2 Medium Severity** vulnerabilities (IP spoofing rate limit bypass and production developer exception pages) remain fully active in the codebase.
* **Definitive Production Verdict:** The application **CANNOT BE DECLARED SECURE OR PRODUCTION-READY** at this stage. While critical remote compromise of the IM Digital system has been mitigated, any authenticated low-privilege user can still compromise corporate email infrastructure, alter physical warehouse stock, and execute arbitrary client-side code against other users.

---

## 2. Re-Audit Methodology & Execution Scope

The re-audit was executed following the **Cloudflare Security Audit Methodology**:
1. **Source-First Verification:** Comprehensive review of all controller endpoints, Razor Page handlers, dependency injection configurations, and authentication middlewares.
2. **Dynamic Regression Testing:** Execution of 15 automated security regression tests against the running application instance (`http://localhost:5182`) to validate boundary enforcement in real-time.
3. **Cross-Subsystem Inspection:** Both application modules were analyzed:
   - **UPMS Core (SMS):** ASP.NET Core MVC covering Sparepart, Maintenance, Line Compatibility, Master Data, Barang Masuk, and Barang Keluar (`sms_database`).
   - **IM Digital:** ASP.NET Core Razor Pages and Web API covering Document Control, Division Production Sheets, Spec Masters, and Digital Compliance Signatures (`IM-Digital`).

---

## 3. Vulnerability Findings & Status Summary

| Finding ID | Vulnerability Title | Original Severity | Run 1 Status | Run 2 Status (Current) | Production Blocker? |
|---|---|:---:|:---:|:---:|:---:|
| **SMS-VULN-001** | Unauthenticated Administrative Document Deletion & Creation in ImController | **CRITICAL** | Confirmed | **RESOLVED** | Cleared |
| **SMS-VULN-002** | Broken Authorization & Non-Repudiation in Digital Signatures | **CRITICAL** | Confirmed | **RESOLVED** | Cleared |
| **SMS-VULN-003** | Stored Cross-Site Scripting (XSS) in Dashboard.cshtml | **HIGH** | Confirmed | **ACTIVE / UNRESOLVED** | **YES** |
| **SMS-VULN-004** | Plaintext Corporate SMTP Password Storage & View Exposure | **HIGH** | Confirmed | **ACTIVE / UNRESOLVED** | **YES** |
| **SMS-VULN-005** | Permissive CORS with Credential Reflection (`SetIsOriginAllowed`) | **HIGH** | Confirmed | **ACTIVE / UNRESOLVED** | **YES** |
| **SMS-VULN-006** | Broken Function Level Authorization on Inventory Mutations | **HIGH** | Confirmed | **ACTIVE / UNRESOLVED** | **YES** |
| **SMS-VULN-007** | IP Rate Limiting & Lockout Bypass via X-Forwarded-For Spoofing | **MEDIUM** | Confirmed | **ACTIVE / UNRESOLVED** | Conditional |
| **SMS-VULN-008** | Unconditional Developer Exception Page in Production Pipeline | **MEDIUM** | Confirmed | **ACTIVE / UNRESOLVED** | Conditional |
| **SMS-VULN-009** | Server-Side Request Forgery (SSRF) & Port Scanning in TestSmtpConnection | **HIGH** | Unverified | **CONFIRMED / ACTIVE** | **YES** |

---

## 4. In-Depth Technical Verification of Remediation (Batch 1)

### 4.1 SMS-VULN-001: ImController Authorization & Role Spoofing
* **Target Files:**
  - `Controllers/ImDigital/ImController.cs`
  - `IM_DIGITAL/PPI.IM.WebApi/Controllers/ImController.cs`
  - `Program.cs`
* **Verification Evidence:**
  - Class-level `[Authorize]` attribute enforces authentication across all API endpoints.
  - In `DeleteDocument(int id)`: Parameter-based role checking (`?username=...`, `X-Username`, `X-User-Role: ADMIN`) was completely deleted. Caller role is determined strictly from the cryptographically signed `ClaimsPrincipal` ticket (`User.IsInRole("ADMIN")`).
  - In `CreateDocument` and `UpdateDocument`: Document authorship is hard-bound to `User.Identity.Name`.
  - In `SaveDivisionData` and `DeleteDivisionData`: Explicit RBAC checks verify `AllowedDivisions` claims or `ADMIN` role. Raw API injection of forged digital signatures into signature divisions is strictly blocked with `HTTP 403 Forbidden`.
  - In `Program.cs`: Unauthenticated requests to `/api/*` now correctly return `HTTP 401 Unauthorized` instead of 302 redirects.
* **Test Verification:** Tests 1, 2, 3, 4, 5, 10, 11 passed (100% rejection of unauthorized calls).
* **Verdict:** **RESOLVED & VERIFIED**.

### 4.2 SMS-VULN-002: Digital Signature Authorization & Non-Repudiation
* **Target Files:**
  - `Pages/ImDigital/Divisions/HeadLab.cshtml.cs`
  - `Pages/ImDigital/Divisions/UpFillingManager.cshtml.cs`
  - `Pages/ImDigital/Divisions/UpFillingSpv.cshtml.cs`
  - `Pages/ImDigital/Divisions/PackagingPole.cshtml.cs`
  - Mirrored copies in `IM_DIGITAL/PPI.IM.WebApi/Pages/Divisions/`
* **Verification Evidence:**
  - All 4 PageModel classes are now protected with `[Authorize]` and `[ValidateAntiForgeryToken]`.
  - In `OnPostVerifyAndSignAsync`:
    - Strict session check (`User.Identity.IsAuthenticated == true`).
    - Impersonation prevention: Callers cannot verify signatures under a different username than their own logged-in account (`!isAdmin && !string.Equals(loggedInUsername, request.SignerUsername?.Trim())` returns `HTTP 403`).
    - Replaced flawed string equality with `PasswordSecurityHelper.VerifyHashedPassword` using NIST SP 800-63B compliant PBKDF2-HMAC-SHA256 (100,000 rounds) and constant-time comparison (`CryptographicOperations.FixedTimeEquals`).
    - Removed insecure fallback password reuse.
  - In `OnPostCommitSignAsync`:
    - Strict session check and mandatory identity matching between `User.Identity.Name` and `request.SignerUsername`.
  - In `OnPostDeleteSignAsync`:
    - Enforced strict `ADMIN` role access control to prevent unauthorized signature retraction.
* **Test Verification:** Tests 6, 7, 8, 9, 12, 13, 14 passed (100% rejection of unauthenticated and impersonated signatures).
* **Verdict:** **RESOLVED & VERIFIED**.

---

## 5. Analysis of Active Unresolved Vulnerabilities

### 5.1 SMS-VULN-003: Stored XSS in Dashboard (`Pages/ImDigital/Dashboard.cshtml`)
* **Status:** **ACTIVE / UNRESOLVED** (Severity: HIGH)
* **Code Location:** `Pages/ImDigital/Dashboard.cshtml` lines 161, 164, 222, 228, 231.
* **Defect:** User-supplied fields `doc.Description` and `doc.AlasanRevisi` are output directly inside inline JavaScript `onclick` attributes using `@Html.Raw(...)`:
  ```html
  onclick="openEditModal(@doc.Id, '@Html.Raw(doc.Description)', '@doc.ImCode', '@doc.KodeSf', '@doc.NoFla', '@doc.TglIssue', '@Html.Raw(doc.AlasanRevisi)')"
  ```
* **Exploitability:** Any user authorized to create or update an IM document can inject a payload such as `'); alert(document.cookie); //`. When any administrator or supervisor loads `/im-digital/dashboard`, the payload executes in their browser context.

### 5.2 SMS-VULN-004: Plaintext Corporate SMTP Credentials in Settings
* **Status:** **ACTIVE / UNRESOLVED** (Severity: HIGH)
* **Code Location:** `Controllers/EmailSettingsController.cs` lines 83–100; `Views/EmailSettings/Index.cshtml` lines 131, 155.
* **Defect:** Corporate Office 365 SMTP passwords are saved unencrypted in `App_Settings`. The `Index()` action has no permission checks (`CanEmailSettings`) and binds the plaintext password directly to the HTML view model:
  ```csharp
  SenderPassword = await GetSettingAsync("sender_password", ""),
  ```
  The view renders this into the HTML input `value` attribute. Any low-privilege operator who logs into the SMS system can navigate to `/EmailSettings` and inspect page source to extract corporate email credentials.

### 5.3 SMS-VULN-005: Permissive CORS with Credential Reflection
* **Status:** **ACTIVE / UNRESOLVED** (Severity: HIGH)
* **Code Location:** `Program.cs` lines 224–231, 351.
* **Defect:** The global CORS policy permits arbitrary origins while reflecting credentials:
  ```csharp
  policy.SetIsOriginAllowed(_ => true).AllowAnyMethod().AllowAnyHeader().AllowCredentials()
  ```
* **Exploitability:** In conjunction with Lax session cookies, a logged-in user visiting any malicious third-party website can have their internal data read and state-changing actions performed on their behalf.

### 5.4 SMS-VULN-006: Broken Function Level Authorization on Inventory Mutations
* **Status:** **ACTIVE / UNRESOLVED** (Severity: HIGH)
* **Code Location:** `Controllers/BarangMasukController.cs` line 141; `Controllers/BarangKeluarController.cs` line 146; `Controllers/MasterDataController.cs` line 216.
* **Defect:** State-changing POST actions (`SubmitBatch`, `SubmitDirect`, `Delete`) lack permission checks. Only UI views hide the buttons. Any authenticated low-privilege user can issue POST requests directly to alter physical warehouse inventory and delete master data.

### 5.5 SMS-VULN-007: IP Rate Limiting Bypass via Header Spoofing
* **Status:** **ACTIVE / UNRESOLVED** (Severity: MEDIUM)
* **Code Location:** `Program.cs` lines 314–316; `Controllers/AccountController.cs` line 56.
* **Defect:** Clearing `KnownIPNetworks` and `KnownProxies` causes Kestrel to trust raw incoming `X-Forwarded-For` headers from arbitrary clients, allowing brute-force attackers to bypass the 15-attempt lockout by randomizing the header.

### 5.6 SMS-VULN-008: Unconditional Developer Exception Page in Production
* **Status:** **ACTIVE / UNRESOLVED** (Severity: MEDIUM)
* **Code Location:** `Program.cs` line 333.
* **Defect:** `app.UseDeveloperExceptionPage()` is registered without checking `app.Environment.IsDevelopment()`. Any unhandled runtime exception in production exposes source code paths, database schema details, and internal diagnostics.

### 5.7 SMS-VULN-009: SSRF & Port Scanning in TestSmtpConnection
* **Status:** **NEWLY CONFIRMED / ACTIVE** (Severity: HIGH)
* **Code Location:** `Controllers/EmailSettingsController.cs` lines 176–205.
* **Defect:** The endpoint `POST /EmailSettings/TestSmtpConnection` accepts arbitrary `server` and `port` parameters from any authenticated user without permission checks (`CanEmailSettings`) or CSRF tokens (`ValidateAntiForgeryToken`). The server attempts a TCP/TLS handshake with the specified server and returns verbose exception messages, allowing authenticated internal network port scanning and SSRF.

---

## 6. Runtime & Infrastructure Verification Items

1. **NV-001 (Reverse Proxy TLS Enforcement):** In local development, HTTP is permitted. In production on Dewacloud, `CookieSecurePolicy.SameAsRequest` will transmit cookies over plaintext HTTP unless NGINX enforces HTTPS redirection and passes `X-Forwarded-Proto https`. *Recommendation: Verify Dewacloud NGINX configuration before go-live.*
2. **NV-002 (Database Network Isolation):** Connection strings in `appsettings.Production.json` point to `node79737-sms-yasulor.user.cloudjkt01.com`. *Recommendation: Verify cloud security groups ensure port 5432 is strictly private and unreachable from the public internet.*

---

## 7. Production Readiness Assessment

```
                      SECURITY READINESS EVALUATION
┌──────────────────────────────────────┬────────────┬─────────────────────────────┐
│ Category                             │ Status     │ Key Observations            │
├──────────────────────────────────────┼────────────┼─────────────────────────────┤
│ 1. Identity & Access Control         │ PARTIAL    │ ImController & Signatures   │
│                                      │            │ secured. Inventory mutation │
│                                      │            │ RBAC still missing.         │
├──────────────────────────────────────┼────────────┼─────────────────────────────┤
│ 2. Core Integrity & Non-Repudiation  │ READY      │ Digital signatures bound    │
│                                      │            │ to authenticated users.     │
├──────────────────────────────────────┼────────────┼─────────────────────────────┤
│ 3. Client-Side Security (XSS/CORS)   │ FAILED     │ Active Stored XSS and       │
│                                      │            │ wild-card CORS in place.    │
├──────────────────────────────────────┼────────────┼─────────────────────────────┤
│ 4. Secrets & Credential Management   │ FAILED     │ Corporate SMTP password     │
│                                      │            │ stored in plaintext & view. │
├──────────────────────────────────────┼────────────┼─────────────────────────────┤
│ 5. Defensive Hardening               │ FAILED     │ Developer exception page and│
│                                      │            │ rate-limit bypass active.   │
└──────────────────────────────────────┴────────────┴─────────────────────────────┘
```

### Final Readiness Verdict
**PRODUCTION READINESS: REJECTED (NO-GO)**

While the remediation of Batch 1 successfully eliminated the most catastrophic risks (unauthenticated data wiping and forged quality signatures), the presence of **5 High Severity** vulnerabilities represents an unacceptable risk to enterprise data integrity, corporate email security, and user session safety. 

Remediation must immediately proceed to **Batch 2** before production release.
