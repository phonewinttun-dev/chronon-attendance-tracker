*** Settings ***
Library           RequestsLibrary
Library           Collections
Library           String
Library           ../libraries/ChrononTestHelpers.py
Resource          ../resources/common.resource
Suite Setup       Setup Security Api Suite
Suite Teardown    Cleanup E2e Users From Local Db    %+chronon.sec%

*** Variables ***
${USER_A}         ${NONE}
${USER_B}         ${NONE}
${SEM_A_ID}       ${NONE}
${MOD_A_ID}       ${NONE}
${SCH_A_ID}       ${NONE}
${SES_A_ID}       ${NONE}
${SES_A_TOKEN}    ${NONE}

*** Keywords ***
Setup Security Api Suite
    Verify Local Api Healthy
    Create Session    api    ${API_URL}    verify=${False}

Auth Headers
    [Arguments]    ${token}
    ${h}=    Create Dictionary    Authorization=Bearer ${token}
    RETURN    ${h}

*** Test Cases ***
01 Security Headers And Correlation ID Sanitization On Health Endpoint
    [Tags]    security    headers
    ${bad_corr}=    Create Dictionary    X-Correlation-ID=evil_header_with_spaces_and_bad_chars!@#$%^&*()_123456789012345678901234567890
    ${resp}=    GET On Session    api    /health    headers=${bad_corr}    expected_status=200
    Dictionary Should Contain Key    ${resp.headers}    X-Content-Type-Options
    Should Be Equal    ${resp.headers['X-Content-Type-Options']}    nosniff
    Dictionary Should Contain Key    ${resp.headers}    X-Frame-Options
    Should Be Equal    ${resp.headers['X-Frame-Options']}    DENY
    Dictionary Should Contain Key    ${resp.headers}    Referrer-Policy
    Dictionary Should Contain Key    ${resp.headers}    Content-Security-Policy
    Should Contain    ${resp.headers['Content-Security-Policy']}    default-src 'none'
    Dictionary Should Contain Key    ${resp.headers}    Permissions-Policy
    Dictionary Should Not Contain Key    ${resp.headers}    X-XSS-Protection
    # Malformed correlation ID must be replaced with a clean GUID
    ${returned_corr}=    Set Variable    ${resp.headers['X-Correlation-ID']}
    Should Not Contain    ${returned_corr}    evil_header
    Should Match Regexp    ${returned_corr}    ^[0-9a-fA-F-]{36}$

02 Unverified Login Blocked And VerifyEmail Zero Pre-OTP Password Oracle
    [Tags]    security    auth    otp    oracle
    ${email}=    Generate Unique Plus Email    sec_a
    ${ts}=    Current Epoch Seconds
    ${reg_body}=    Create Dictionary
    ...    fullName=Security User A
    ...    email=${email}
    ...    password=${DEFAULT_PASS}
    ...    confirmPassword=${DEFAULT_PASS}
    POST On Session    api    /api/Auth/register    json=${reg_body}    expected_status=200

    # Login before verification must return 403 Forbidden
    ${login_body}=    Create Dictionary    email=${email}    password=${DEFAULT_PASS}
    ${unver_resp}=    POST On Session    api    /api/Auth/login    json=${login_body}    expected_status=403
    Should Contain    ${unver_resp.text}    verify

    # Oracle check: wrong password + dummy code vs right password + dummy code must return IDENTICAL error
    ${wrong_pw_body}=    Create Dictionary    email=${email}    code=000000    password=WrongPassword!99
    ${wrong_pw_resp}=    POST On Session    api    /api/Auth/verify-email    json=${wrong_pw_body}    expected_status=400
    ${right_pw_body}=    Create Dictionary    email=${email}    code=000000    password=${DEFAULT_PASS}
    ${right_pw_resp}=    POST On Session    api    /api/Auth/verify-email    json=${right_pw_body}    expected_status=400
    ${msg_wrong}=    Set Variable    ${wrong_pw_resp.json()['message']}
    ${msg_right}=    Set Variable    ${right_pw_resp.json()['message']}
    Should Be Equal    ${msg_wrong}    ${msg_right}    msg=Pre-OTP password oracle detected: '${msg_wrong}' != '${msg_right}'

    # Complete real Gmail OTP verification for User A (still succeeds within 5 attempts)
    ${otp}=    Fetch Latest Otp From Gmail    ${email}    Verify your Chronon email    60    ${ts}
    ${ver_body}=    Create Dictionary    email=${email}    code=${otp}    password=${DEFAULT_PASS}
    ${ver_resp}=    POST On Session    api    /api/Auth/verify-email    json=${ver_body}    expected_status=200
    ${data}=    Set Variable    ${ver_resp.json()['data']}
    ${user_a}=    Create Dictionary
    ...    email=${email}
    ...    password=${DEFAULT_PASS}
    ...    accessToken=${data['accessToken']}
    ...    refreshToken=${data['refreshToken']}
    Set Suite Variable    ${USER_A}    ${user_a}

03 Seed User A Resources Verify MagicLinkToken Masked And Register User B
    [Tags]    security    setup
    ${h_a}=    Auth Headers    ${USER_A['accessToken']}
    ${sem_body}=    Create Dictionary
    ...    name=SecTest Sem A
    ...    startDate=2026-12-01
    ...    endDate=2027-01-31
    ...    lectureEndDate=2027-01-20
    ${sem_resp}=    POST On Session    api    /api/Semesters    json=${sem_body}    headers=${h_a}    expected_status=201
    Set Suite Variable    ${SEM_A_ID}    ${sem_resp.json()['data']['id']}

    ${sch_entry}=    Create Dictionary    dayOfWeek=${1}    startTime=09:00:00    endTime=10:30:00
    ${sch_list}=    Create List    ${sch_entry}
    ${mod_body}=    Create Dictionary
    ...    name=SecTest Module A
    ...    moduleCode=SEC-101
    ...    teacherName=Dr. Audit
    ...    semesterId=${SEM_A_ID}
    ...    schedules=${sch_list}
    ...    generateSessions=${True}
    ...    syncWithGoogleCalendar=${False}
    ${mod_resp}=    POST On Session    api    /api/Modules    json=${mod_body}    headers=${h_a}    expected_status=201
    Set Suite Variable    ${MOD_A_ID}    ${mod_resp.json()['data']['id']}
    Set Suite Variable    ${SCH_A_ID}    ${mod_resp.json()['data']['schedules'][0]['id']}

    ${ses_params}=    Create Dictionary    semesterId=${SEM_A_ID}    moduleId=${MOD_A_ID}
    ${ses_resp}=    GET On Session    api    /api/ClassSessions    params=${ses_params}    headers=${h_a}    expected_status=200
    ${sessions}=    Set Variable    ${ses_resp.json()['data']['data']}
    Should Not Be Empty    ${sessions}
    # L-03: MagicLinkToken must be masked as Guid.Empty in list responses
    Should Be Equal    ${sessions[0]['magicLinkToken']}    00000000-0000-0000-0000-000000000000
    Set Suite Variable    ${SES_A_ID}    ${sessions[0]['id']}
    ${real_token}=    Get Magic Link Token From Local Db    ${SES_A_ID}
    Set Suite Variable    ${SES_A_TOKEN}    ${real_token}

    ${user_b}=    Register And Verify User Via Api    sec_b    Security User B
    Set Suite Variable    ${USER_B}    ${user_b}

04 Horizontal IDOR Probes User B Cannot Access Or Mutate User A Resources
    [Tags]    security    idor    bola
    ${h_b}=    Auth Headers    ${USER_B['accessToken']}

    GET On Session    api    /api/Semesters/${SEM_A_ID}    headers=${h_b}    expected_status=404
    ${patch_sem}=    Create Dictionary    name=Pwned Sem    startDate=2026-12-01    endDate=2027-01-31
    PATCH On Session    api    /api/Semesters/${SEM_A_ID}    json=${patch_sem}    headers=${h_b}    expected_status=404
    DELETE On Session    api    /api/Semesters/${SEM_A_ID}    headers=${h_b}    expected_status=404

    ${get_mod_b}=    GET On Session    api    /api/Modules/${MOD_A_ID}    headers=${h_b}    expected_status=any
    Should Be True    ${get_mod_b.status_code} in (400, 403, 404)
    ${link_mod}=    Create Dictionary    name=CrossLink    moduleCode=XL-1    semesterId=${SEM_A_ID}
    ${link_resp}=    POST On Session    api    /api/Modules    json=${link_mod}    headers=${h_b}    expected_status=any
    Should Be True    ${link_resp.status_code} in (400, 403, 404)

    ${sch_body}=    Create Dictionary    dayOfWeek=${2}    startTime=10:00:00    endTime=11:00:00
    ${sch_link}=    POST On Session    api    /api/modules/${MOD_A_ID}/recurring-schedules/${SEM_A_ID}    json=${sch_body}    headers=${h_b}    expected_status=any
    Should Be True    ${sch_link.status_code} in (400, 403, 404)
    ${sch_del}=    DELETE On Session    api    /api/recurring-schedules/${SCH_A_ID}    headers=${h_b}    expected_status=any
    Should Be True    ${sch_del.status_code} in (400, 403, 404)

    GET On Session    api    /api/ClassSessions/${SES_A_ID}    headers=${h_b}    expected_status=404
    ${st_body}=    Create Dictionary    status=Present
    PATCH On Session    api    /api/ClassSessions/${SES_A_ID}/status    json=${st_body}    headers=${h_b}    expected_status=404
    ${ids}=    Create List    ${SES_A_ID}
    ${bulk_body}=    Create Dictionary    sessionIds=${ids}    status=Absent
    PATCH On Session    api    /api/ClassSessions/bulk-status    json=${bulk_body}    headers=${h_b}    expected_status=404
    DELETE On Session    api    /api/ClassSessions/${SES_A_ID}    headers=${h_b}    expected_status=404

    ${an_resp}=    GET On Session    api    /api/Analytics/overall/${SEM_A_ID}    headers=${h_b}    expected_status=any
    Should Be True    ${an_resp.status_code} in (400, 403, 404)
    ${dash_resp}=    GET On Session    api    /api/semesters/${SEM_A_ID}/dashboard/summary    headers=${h_b}    expected_status=any
    Should Be True    ${dash_resp.status_code} in (400, 403, 404)
    ${search_params}=    Create Dictionary    name=SecTest
    ${search_resp}=    GET On Session    api    /api/Search/semesters    params=${search_params}    headers=${h_b}    expected_status=200
    Should Be Empty    ${search_resp.json()['data']['data']}

05 Vertical RBAC Probes Regular User Blocked From Admin Endpoints
    [Tags]    security    rbac
    ${h_b}=    Auth Headers    ${USER_B['accessToken']}
    GET On Session    api    /api/Auth/users    headers=${h_b}    expected_status=403
    DELETE On Session    api    /api/Auth/users/1    headers=${h_b}    expected_status=403
    GET On Session    api    /api/RolePermission/roles    headers=${h_b}    expected_status=403
    GET On Session    api    /api/RolePermission/permissions    headers=${h_b}    expected_status=403
    ${role_body}=    Create Dictionary    roleName=HackerAdmin
    POST On Session    api    /api/RolePermission/roles    json=${role_body}    headers=${h_b}    expected_status=403

06 Validation Edge Cases Invalid Session Status Returns 400
    [Tags]    validation
    ${h_a}=    Auth Headers    ${USER_A['accessToken']}
    ${bad_status}=    Create Dictionary    status=InvalidHackedStatus
    ${r1}=    PATCH On Session    api    /api/ClassSessions/${SES_A_ID}/status    json=${bad_status}    headers=${h_a}    expected_status=400
    ${ids}=    Create List    ${SES_A_ID}
    ${bad_bulk}=    Create Dictionary    sessionIds=${ids}    status=InvalidHackedStatus
    ${r2}=    PATCH On Session    api    /api/ClassSessions/bulk-status    json=${bad_bulk}    headers=${h_a}    expected_status=400

07 MagicLink Invalid Token And Out-Of-Window Probe
    [Tags]    security    magiclink
    ${r_invalid}=    GET On Session    api    /api/ClassSessions/magic-link/00000000-0000-0000-0000-000000000000    expected_status=200
    Should Contain    ${r_invalid.text}    Invalid attendance link
    ${r_window}=    GET On Session    api    /api/ClassSessions/magic-link/${SES_A_TOKEN}    expected_status=200
    Should Contain    ${r_window.text}    Outside of attendance window

08 ForgotPassword And ResetPassword Zero Account Enumeration Oracle
    [Tags]    security    otp    oracle
    ${nonexistent}=    Set Variable    nonexistent.user.999999@example.com
    ${fp_fake}=    Create Dictionary    email=${nonexistent}
    ${fp_real}=    Create Dictionary    email=${USER_A['email']}
    POST On Session    api    /api/Auth/forgot-password    json=${fp_fake}    expected_status=200
    POST On Session    api    /api/Auth/forgot-password    json=${fp_real}    expected_status=200

    ${rp_fake}=    Create Dictionary    email=${nonexistent}    code=000000    newPassword=${UPDATED_PASS}    confirmPassword=${UPDATED_PASS}
    ${rp_real}=    Create Dictionary    email=${USER_A['email']}    code=000000    newPassword=${UPDATED_PASS}    confirmPassword=${UPDATED_PASS}
    ${res_fake}=    POST On Session    api    /api/Auth/reset-password    json=${rp_fake}    expected_status=400
    ${res_real}=    POST On Session    api    /api/Auth/reset-password    json=${rp_real}    expected_status=400
    Should Be Equal    ${res_fake.json()['message']}    ${res_real.json()['message']}

09 Refresh Token Atomic Rotation And Post-Grace Reuse Family Revocation
    [Tags]    security    token-hijacking
    # Rotate User B's refresh token once
    ${old_rt}=    Set Variable    ${USER_B['refreshToken']}
    ${ref_body}=    Create Dictionary    refreshToken=${old_rt}
    ${rot1}=    POST On Session    api    /api/Auth/refresh-token    json=${ref_body}    expected_status=200
    ${new_rt}=    Set Variable    ${rot1.json()['data']['refreshToken']}
    Should Not Be Equal    ${old_rt}    ${new_rt}

    # Concurrent refresh race test: fire 5 parallel calls with new_rt -> strictly 1 must succeed
    ${p}=    Create Dictionary    refreshToken=${new_rt}
    ${payloads}=    Create List    ${p}    ${p}    ${p}    ${p}    ${p}
    ${results}=    Send Concurrent Post Requests    ${API_URL}/api/Auth/refresh-token    ${payloads}
    ${success_list}=    Evaluate    [r for r in $results if r['status'] == 200]
    Length Should Be    ${success_list}    1
    ${live_rt}=    Set Variable    ${success_list[0]['body']['data']['refreshToken']}

    # Wait 6 seconds (> 5s multi-tab grace window) then replay revoked old_rt
    Sleep    6s
    POST On Session    api    /api/Auth/refresh-token    json=${ref_body}    expected_status=400

    # Family revocation MUST have invalidated live_rt
    ${check_live}=    Create Dictionary    refreshToken=${live_rt}
    POST On Session    api    /api/Auth/refresh-token    json=${check_live}    expected_status=400

10 Account Lockout Enforces 423 Locked For 15 Minutes After Five Failed Logins
    [Tags]    security    lockout
    ${bad_login}=    Create Dictionary    email=${USER_B['email']}    password=WrongPassword!999
    FOR    ${attempt}    IN RANGE    1    5
        ${resp}=    POST On Session    api    /api/Auth/login    json=${bad_login}    expected_status=400
        Should Contain    ${resp.json()['message']}    Invalid email or password
    END
    ${fifth}=    POST On Session    api    /api/Auth/login    json=${bad_login}    expected_status=423
    Should Contain    ${fifth.json()['message']}    15 minutes
    # Even the correct password must be rejected with 423 while locked
    ${good_login}=    Create Dictionary    email=${USER_B['email']}    password=${USER_B['password']}
    ${locked_resp}=    POST On Session    api    /api/Auth/login    json=${good_login}    expected_status=423
    Should Contain    ${locked_resp.json()['message']}    15 minutes
