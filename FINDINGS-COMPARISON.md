# 📊 Findings Comparison: Initial Audit (Run 1) vs. Re-Audit (Run 2)
**Project:** SMS-Website  
**Lead Auditor:** Senior Application Security Engineer  
**Date:** 26 November 2026  

---

## 1. Executive Metrics Comparison

| Metric | Initial Audit (Run 1) | Re-Audit (Run 2) | Change (Delta) |
|---|:---:|:---:|:---:|
| **Total Confirmed Vulnerabilities** | 8 | 7 | **-1 Net** (-2 Resolved, +1 Promoted) |
| **Critical Severity Vulnerabilities** | **2** | **0** | **-2 (100% Eliminated)** 🟢 |
| **High Severity Vulnerabilities** | **4** | **5** | **+1 (SSRF Confirmed)** 🔴 |
| **Medium Severity Vulnerabilities** | **2** | **2** | **0 (Unchanged)** 🟡 |
| **Needs Validation Items** | 3 | 2 | **-1 (Promoted to Confirmed Finding)** |
| **Remediation Batches Completed** | 0 | 1 (Batch 1: Critical) | **+1 Batch Verified** |
| **Production Readiness Decision** | 🛑 REJECTED | 🛑 REJECTED | Unchanged (Blocked by High-Severity) |

---

## 2. Side-by-Side Vulnerability Ledger

| Finding ID | Vulnerability Title | Run 1 Severity | Run 1 Status | Run 2 Severity | Run 2 Status | Delta & Remediation Summary |
|---|---|:---:|:---:|:---:|:---:|---|
| **SMS-VULN-001** | Unauthenticated Administrative Document Deletion & Creation in `ImController` | **CRITICAL** | Confirmed | **CRITICAL** | **RESOLVED** 🟢 | **FIXED:** Added class-level `[Authorize]`, removed spoofable parameters/headers, enforced `ADMIN` RBAC, and secured REST status codes (401/403). |
| **SMS-VULN-002** | Broken Authorization & Non-Repudiation in Digital Signatures | **CRITICAL** | Confirmed | **CRITICAL** | **RESOLVED** 🟢 | **FIXED:** Enforced mandatory session matching between logged-in user and signer, applied `PasswordSecurityHelper` PBKDF2 hashing, and enforced anti-forgery tokens. |
| **SMS-VULN-003** | Stored Cross-Site Scripting (XSS) in `Dashboard.cshtml` | **HIGH** | Confirmed | **HIGH** | **UNRESOLVED** 🔴 | **QUEUED (Batch 2):** Unencoded `@Html.Raw(...)` in inline `onclick` attributes remains active in the dashboard. |
| **SMS-VULN-004** | Plaintext Corporate SMTP Password Storage & View Exposure | **HIGH** | Confirmed | **HIGH** | **UNRESOLVED** 🔴 | **QUEUED (Batch 2):** Plaintext password storage and echo in `EmailSettings` view remains active. |
| **SMS-VULN-005** | Permissive CORS with Credential Reflection | **HIGH** | Confirmed | **HIGH** | **UNRESOLVED** 🔴 | **QUEUED (Batch 2):** `SetIsOriginAllowed(_ => true)` with `AllowCredentials()` remains active in `Program.cs`. |
| **SMS-VULN-006** | Broken Function Level Authorization on Inventory Mutations | **HIGH** | Confirmed | **HIGH** | **UNRESOLVED** 🔴 | **QUEUED (Batch 2):** POST mutation actions (`SubmitBatch`, `SubmitDirect`) still lack server-side permission checks. |
| **SMS-VULN-007** | IP Rate Limiting Bypass via `X-Forwarded-For` Spoofing | **MEDIUM** | Confirmed | **MEDIUM** | **UNRESOLVED** 🟡 | **QUEUED (Batch 3):** Kestrel clears known proxies/networks, trusting client-controlled IP headers. |
| **SMS-VULN-008** | Unconditional Developer Exception Page in Production Pipeline | **MEDIUM** | Confirmed | **MEDIUM** | **UNRESOLVED** 🟡 | **QUEUED (Batch 3):** `UseDeveloperExceptionPage()` still registered unconditionally in `Program.cs`. |
| **SMS-VULN-009** *(New)* | Server-Side Request Forgery (SSRF) & Port Scanning in `TestSmtpConnection` | N/A | *NV-003* | **HIGH** | **CONFIRMED / UNRESOLVED** 🔴 | **PROMOTED FROM NV-003:** Missing CSRF, missing permission checks, and arbitrary destination socket connections confirm active SSRF vulnerability. |

---

## 3. Detailed Item-by-Item Delta Analysis

### 3.1 SMS-VULN-001 (ImController Authorization)
* **Initial State (Run 1):** The endpoint `DELETE /api/im/{id}` accepted `?username=...` and headers `X-Username`, `X-User-Role: ADMIN`. Anyone could send `curl -X DELETE http://target/api/im/1 -H "X-User-Role: ADMIN"` and soft-delete manufacturing quality documents without authenticating.
* **Current State (Run 2):** The class is decorated with `[Authorize]`. The parameter list was stripped of all identity parameters. Identity and roles are read strictly from `User.IsInRole("ADMIN")`. Anonymous calls receive `HTTP 401 Unauthorized`; low-privilege users receive `HTTP 403 Forbidden`.
* **Risk Reduction:** **100% reduction** in remote document destruction risk.

### 3.2 SMS-VULN-002 (Digital Signature Non-Repudiation)
* **Initial State (Run 1):** In `HeadLabModel`, `UpFillingManagerModel`, `UpFillingSpvModel`, and `PackagingPoleModel`, the commit endpoint `OnPostCommitSignAsync` accepted `{ ImId: 1, SignerUsername: "nia" }` and recorded the signature under Nia's name regardless of who was logged in. Furthermore, `OnPostVerifyAndSignAsync` evaluated passwords using direct string comparison against new random hashes or plaintext.
* **Current State (Run 2):** Both verify and commit endpoints enforce `User.Identity.IsAuthenticated == true` and verify that `request.SignerUsername` matches `User.Identity.Name` (unless caller is an Administrator). Password verification uses standard PBKDF2-HMAC-SHA256 with constant-time equality. Anti-forgery tokens are strictly enforced.
* **Risk Reduction:** **100% reduction** in quality compliance legal forgery risk.

### 3.3 SMS-VULN-009 (Promotion of NV-003 to Confirmed SSRF)
* **Initial State (Run 1):** Identified as a runtime hypothesis (`NV-003`) regarding whether internal ports could be scanned via `TestSmtpConnection`.
* **Current State (Run 2):** Code examination confirmed that `POST /EmailSettings/TestSmtpConnection` accepts arbitrary `server` and `port` inputs from any authenticated user, lacks `[ValidateAntiForgeryToken]`, lacks `CanEmailSettings` permission checks, and executes a direct TCP socket connection (`new SmtpClient(server, port)`). Detailed error messages reveal whether the remote port is open, closed, or timed out. This is a **confirmed High-Severity SSRF vulnerability**.

---

## 4. Threat Vector & Attack Surface Reduction

```
                    ATTACK SURFACE THREAT VECTOR REDUCTION
┌──────────────────────────────────────┬─────────────┬─────────────┬─────────────┐
│ Attack Vector                        │ Run 1 State │ Run 2 State │ Status      │
├──────────────────────────────────────┼─────────────┼─────────────┼─────────────┤
│ Remote Anonymous Document Deletion   │ VULNERABLE  │ BLOCKED     │ Resolved    │
├──────────────────────────────────────┼─────────────┼─────────────┼─────────────┤
│ Forged Compliance Signatures         │ VULNERABLE  │ BLOCKED     │ Resolved    │
├──────────────────────────────────────┼─────────────┼─────────────┼─────────────┤
│ Unauthenticated API Data Ingestion   │ VULNERABLE  │ BLOCKED     │ Resolved    │
├──────────────────────────────────────┼─────────────┼─────────────┼─────────────┤
│ Cross-Site Scripting (XSS) Session   │ VULNERABLE  │ VULNERABLE  │ Active      │
│ Hijacking via IM Dashboard           │             │             │             │
├──────────────────────────────────────┼─────────────┼─────────────┼─────────────┤
│ Office 365 Email Account Exfiltration│ VULNERABLE  │ VULNERABLE  │ Active      │
├──────────────────────────────────────┼─────────────┼─────────────┼─────────────┤
│ Cross-Origin Data Theft (CORS)       │ VULNERABLE  │ VULNERABLE  │ Active      │
├──────────────────────────────────────┼─────────────┼─────────────┼─────────────┤
│ Warehouse Stock Adjustment Bypass    │ VULNERABLE  │ VULNERABLE  │ Active      │
├──────────────────────────────────────┼─────────────┼─────────────┼─────────────┤
│ Internal Network SSRF Port Scanning  │ UNVERIFIED  │ VULNERABLE  │ Active      │
└──────────────────────────────────────┴─────────────┴─────────────┴─────────────┘
```

---

## 5. Summary Conclusion

The comparison between Run 1 and Run 2 demonstrates solid, verifiable progress on the most critical architectural vulnerabilities (**SMS-VULN-001** and **SMS-VULN-002**). However, the attack surface remains exposed to authenticated low-privilege exploitation across inventory data, corporate secrets, and client-side execution. 

Immediate implementation of **Batch 2** is mandatory to eliminate all remaining High Severity findings.
