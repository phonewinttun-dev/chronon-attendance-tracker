*** Settings ***
Library           SeleniumLibrary
Library           RequestsLibrary
Library           Collections
Library           ../libraries/ChrononTestHelpers.py
Resource          ../resources/common.resource
Suite Setup       Setup Academic E2E Suite
Suite Teardown    Close Browser And Cleanup E2e Data

*** Variables ***
${E2E_USER}       ${NONE}
${USER_DB_ID}     ${NONE}

*** Keywords ***
Setup Academic E2E Suite
    Verify Local Api Healthy
    ${user}=    Register And Verify User Via Api    ui_acad    Academic E2E Student
    Set Suite Variable    ${E2E_USER}    ${user}
    ${db_user}=    Get User State From Local Db    ${user['email']}
    Set Suite Variable    ${USER_DB_ID}    ${db_user['userId']}
    Open Chronon Browser
    Go To    ${WEB_URL}/login
    Wait For Blazor Ready
    Wait Until Element Is Visible    id:login-email    15s
    Input Text        id:login-email       ${user['email']}
    Input Password    id:login-password    ${user['password']}
    Click Button      css:button[type='submit']
    Wait Until Location Contains    /dashboard    20s
    Wait Until Page Contains        No Semesters Found    15s

*** Test Cases ***
01 Create And Edit Semester Via UI
    [Tags]    smoke    semesters    e2e    browser
    Click Element    xpath://a[@href='semesters']
    Wait Until Location Contains    /semesters    10s
    Wait Until Page Contains    No semesters found    15s

    Click Element    xpath://button[normalize-space(.)='New Semester']
    Wait Until Page Contains    Create New Semester    10s
    Clear And Input Text    xpath://input[@placeholder='e.g. Fall 2026']    E2E Fall 2026

    # Fill Start Date, End Date, Lecture End Date (dd-MM-yyyy)
    ${date_inputs}=    Get WebElements    xpath://input[@placeholder='dd-MM-yyyy']
    Length Should Be    ${date_inputs}    3
    Clear And Input Text    ${date_inputs[0]}    01-12-2026
    Clear And Input Text    ${date_inputs[1]}    31-01-2027
    Clear And Input Text    ${date_inputs[2]}    20-01-2027
    Click Button    xpath://button[@type='submit' and contains(normalize-space(.),'Create Semester')]

    Wait Until Page Contains    E2E Fall 2026    15s
    Assert No Blazor Error Banner

    # Edit semester name
    Click Element    xpath://tr[contains(.,'E2E Fall 2026')]//button[normalize-space(.)='Edit']
    Wait Until Page Contains    Edit Semester    10s
    Clear And Input Text    xpath://input[@placeholder='e.g. Fall 2026']    E2E Fall 2026 Renamed
    Click Button    xpath://button[@type='submit' and contains(normalize-space(.),'Save Changes')]
    Wait Until Page Contains    E2E Fall 2026 Renamed    15s
    Assert No Blazor Error Banner

02 Create Module With Recurring Schedule And Auto-Generate Sessions
    [Tags]    smoke    modules    schedules    sessions    e2e    browser
    Click Element    xpath://a[@href='modules']
    Wait Until Location Contains    /modules    10s
    Click Element    xpath://button[normalize-space(.)='New Module']
    Wait Until Element Is Visible    id:create-module-name    10s

    Input Text    id:create-module-name       Software Engineering
    Input Text    id:create-module-code       CS-301
    Input Text    id:create-module-teacher    Dr. Lin
    Select Custom Dropdown Option By Button Id    create-module-semester    E2E Fall 2026 Renamed

    # Add a time slot (defaults to Monday 09:00-10:00 or valid slot)
    Click Element    xpath://button[contains(normalize-space(.),'+ Add time slot')]
    Wait Until Element Is Visible    id:schedule-0-day    10s

    Click Button    xpath://button[@type='submit' and contains(normalize-space(.),'Create Module')]
    Wait Until Page Contains    Software Engineering    15s
    Wait Until Page Contains    CS-301    10s
    Assert No Blazor Error Banner

    # Verify sessions were generated in DB
    ${counts}=    Count Active Rows For User In Local Db    ${USER_DB_ID}
    Should Be Equal As Integers    ${counts['semesters']}    1
    Should Be Equal As Integers    ${counts['modules']}      1
    Should Be Equal As Integers    ${counts['schedules']}    1
    Should Be True    ${counts['sessions']} > 0    msg=Expected generated sessions > 0, got ${counts['sessions']}

03 Search Module Via UI Search Bar
    [Tags]    search    modules    e2e    browser
    Wait Until Element Is Visible    id:module-search    10s
    Input Text    id:module-search    CS-301
    Click Element    xpath://button[normalize-space(.)='Search']
    Sleep    0.6s
    Page Should Contain    Software Engineering
    Click Element    xpath://button[@aria-label='Clear search']
    Sleep    0.4s
    Assert No Blazor Error Banner

04 Attendance Single And Bulk Marking Flow
    [Tags]    smoke    attendance    e2e    browser
    Click Element    xpath://a[@href='attendance']
    Wait Until Location Contains    /attendance    10s
    # Broaden From/To date filters to cover full semester (defaults to today only)
    ${att_dates}=    Get WebElements    xpath://input[@placeholder='dd-MM-yyyy']
    Length Should Be    ${att_dates}    2
    Clear And Input Text    ${att_dates[0]}    01-12-2026
    Press Keys              ${att_dates[0]}    TAB
    Clear And Input Text    ${att_dates[1]}    31-01-2027
    Press Keys              ${att_dates[1]}    TAB
    Wait Until Page Contains    Software Engineering    15s

    # Single mark first row -> Present
    ${action_btns}=    Get WebElements    xpath://button[@aria-label='Session actions']
    Should Not Be Empty    ${action_btns}
    Click Element    ${action_btns[0]}
    Wait Until Element Is Visible    xpath://button[contains(normalize-space(.),'Present')]    10s
    Click Element    xpath://button[contains(normalize-space(.),'Present')]
    Wait Until Page Contains    Confirm Status Change    10s
    Click Element    xpath://button[normalize-space(.)='Yes, Change']
    Wait Until Page Contains    Present    15s
    Sleep    0.5s

    # Single mark second row -> Absent
    ${action_btns2}=    Get WebElements    xpath://button[@aria-label='Session actions']
    ${btn_count}=    Get Length    ${action_btns2}
    IF    ${btn_count} >= 2
        Click Element    ${action_btns2[1]}
        Wait Until Element Is Visible    xpath://button[contains(normalize-space(.),'Absent')]    10s
        Click Element    xpath://button[contains(normalize-space(.),'Absent')]
        Wait Until Page Contains    Confirm Status Change    10s
        Click Element    xpath://button[normalize-space(.)='Yes, Change']
        Wait Until Page Contains    Absent    15s
        Sleep    0.5s
    END

    # Bulk mark 3rd & 4th row -> Cancelled
    ${checkboxes}=    Get WebElements    xpath://tbody//input[@type='checkbox']
    ${cb_count}=    Get Length    ${checkboxes}
    IF    ${cb_count} >= 4
        Click Element    ${checkboxes[2]}
        Click Element    ${checkboxes[3]}
        Wait Until Page Contains    2 session(s) selected    10s
        Click Element    xpath://button[normalize-space(.)='Cancelled']
        Wait Until Page Contains    Bulk Status Update    10s
        Click Element    xpath://button[normalize-space(.)='Yes, Update All']
        Wait Until Page Contains    Cancelled    15s
        Sleep    0.5s
    END
    Assert No Blazor Error Banner

05 Calendar And Dashboard Analytics Render Correctly
    [Tags]    smoke    calendar    dashboard    analytics    e2e    browser
    Click Element    xpath://a[@href='calendar']
    Wait Until Location Contains    /calendar    10s
    Wait Until Page Contains    Schedule Calendar    15s
    Assert No Blazor Error Banner

    Click Element    xpath://a[@href='dashboard']
    Wait Until Location Contains    /dashboard    10s
    Wait Until Page Contains    E2E Fall 2026 Renamed    15s
    Wait Until Page Contains    50%    15s
    # Switch breakdown tabs (Weekly, Monthly, By Module)
    Click Element    xpath://button[normalize-space(.)='Weekly']
    Sleep    0.3s
    Click Element    xpath://button[normalize-space(.)='Monthly']
    Sleep    0.3s
    Click Element    xpath://button[normalize-space(.)='By Module']
    Sleep    0.3s
    Page Should Contain    Software Engineering
    Assert No Blazor Error Banner

06 Sessions Page Renders And Generate Sessions Is Idempotent
    [Tags]    sessions    e2e    browser
    ${before_counts}=    Count Active Rows For User In Local Db    ${USER_DB_ID}
    Click Element    xpath://a[@href='sessions']
    Wait Until Location Contains    /sessions    10s
    Wait Until Page Contains    Software Engineering    15s
    # Click View Sessions button inside module card
    Click Element    xpath://button[normalize-space(.)='View Sessions']
    Wait Until Element Is Visible    xpath://button[contains(normalize-space(.),'Generate Sessions')]    15s
    Click Element    xpath://button[contains(normalize-space(.),'Generate Sessions')]
    Sleep    1.5s
    ${after_counts}=    Count Active Rows For User In Local Db    ${USER_DB_ID}
    Should Be Equal As Integers    ${after_counts['sessions']}    ${before_counts['sessions']}
    Assert No Blazor Error Banner

07 Cascade Soft-Delete Semester Cleans Up Modules Schedules And Sessions
    [Tags]    smoke    delete    cascade    e2e    browser
    Click Element    xpath://a[@href='semesters']
    Wait Until Location Contains    /semesters    10s
    Wait Until Page Contains    E2E Fall 2026 Renamed    15s
    Click Element    xpath://tr[contains(.,'E2E Fall 2026 Renamed')]//button[normalize-space(.)='Delete']
    Wait Until Element Is Visible    xpath://div[@role='dialog']    10s
    Click Element    xpath://div[@role='dialog']//button[contains(@class,'neo-btn-destructive')]
    Wait Until Page Contains    No semesters found    15s
    Assert No Blazor Error Banner

    # Verify DB cascade soft-delete
    ${counts}=    Count Active Rows For User In Local Db    ${USER_DB_ID}
    Should Be Equal As Integers    ${counts['semesters']}    0
    Should Be Equal As Integers    ${counts['modules']}      0
    Should Be Equal As Integers    ${counts['schedules']}    0
    Should Be Equal As Integers    ${counts['sessions']}     0
