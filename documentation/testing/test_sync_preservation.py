import os
import openpyxl
from sync_im_digital_docs import run_synchronization, DOC_DIR

def test_preservation():
    ft_path = os.path.join(DOC_DIR, "Functional-Testing.xlsx")
    
    # 1. Open Functional-Testing.xlsx and inject a manual entry
    wb = openpyxl.load_workbook(ft_path)
    ws = wb["Functional Test Cases"]
    # Row 5 is TC-IM-AUTH-001; col 8 is Actual Result, col 11 is Tester
    sample_tester = "QA-Inspector-Manual"
    sample_result = "Manual staging observation: login redirect verified OK"
    ws.cell(row=5, column=8, value=sample_result)
    ws.cell(row=5, column=11, value=sample_tester)
    wb.save(ft_path)
    print(f"[Step 1] Injected manual tester entry into row 5: Tester='{sample_tester}', Result='{sample_result}'")

    # 2. Run synchronization
    print("[Step 2] Executing synchronization run...")
    success = run_synchronization(mode="test_preservation")
    assert success, "Synchronization failed!"

    # 3. Reload workbook and verify manual entries were preserved
    wb_reloaded = openpyxl.load_workbook(ft_path)
    ws_reloaded = wb_reloaded["Functional Test Cases"]
    res_val = ws_reloaded.cell(row=5, column=8).value
    tester_val = ws_reloaded.cell(row=5, column=11).value
    print(f"[Step 3] Re-inspected row 5 after sync: Tester='{tester_val}', Result='{res_val}'")

    assert res_val == sample_result, f"Manual result was lost! Expected '{sample_result}', got '{res_val}'"
    assert tester_val == sample_tester, f"Manual tester was lost! Expected '{sample_tester}', got '{tester_val}'"
    print("\n[+] VALIDATION PASSED: Manual entries are 100% preserved during automated synchronization!")

    # 4. Clean back to unassigned baseline
    ws_reloaded.cell(row=5, column=8, value="")
    ws_reloaded.cell(row=5, column=11, value="")
    wb_reloaded.save(ft_path)
    print("[Step 4] Reset baseline back to clean state.")

if __name__ == "__main__":
    test_preservation()
