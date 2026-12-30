local M = {}

local dofile, getmetatable, ipairs, next, pairs, pcall, rawequal, rawget, setmetatable, tostring, type, xpcall =
    dofile, getmetatable, ipairs, next, pairs, pcall, rawequal, rawget, setmetatable, tostring, type, xpcall
local print, error, traceback = print, error, debug.traceback
local getinfo, getlocal, getMetatable, getupvalue = debug.getinfo, debug.getlocal, debug.getmetatable, debug.getupvalue

local GREEN = "\27[32m"
local RED = "\27[31m"
local YELLOW = "\27[33m"
local DIM = "\27[2m"
local RESET = "\27[0m"

local MAX_DEPTH = 4
local MAX_ENTRIES = 20

local state = {
    passed = 0,
    failed = 0,
    skipped = 0,
    failures = {},
    groups = {},
    filter = "",
    quiet = false,
    errorText = tostring,
    asyncSteps = setmetatable({}, { __mode = "k" }),
}

local function newGroup(name)
    return { name = name, beforeEach = {}, afterEach = {} }
end

local function currentGroup()
    return state.groups[#state.groups]
end

local function indentOf(depth)
    return string.rep("  ", depth - 1)
end

local function fullName(name)
    local names = {}
    for i = 2, #state.groups do names[#names + 1] = state.groups[i].name end
    names[#names + 1] = name
    return table.concat(names, " > ")
end

local function matchesFilter(name)
    return string.find(name, state.filter, 1, true) ~= nil
end

local function printFileHeading()
    if state.isFilePrinted then return end
    state.isFilePrinted = true
    print("")
    print(DIM .. "--- " .. state.currentFile .. " ---" .. RESET)
end

local function printHeadings()
    printFileHeading()
    for depth = 2, #state.groups do
        local group = state.groups[depth]
        if not group.isPrinted then
            group.isPrinted = true
            print(indentOf(depth - 1) .. group.name)
        end
    end
end

local function printResult(color, mark, name, details)
    printHeadings()
    local indent = indentOf(#state.groups)
    print(indent .. color .. mark .. RESET .. " " .. name)
    for line in (details or ""):gmatch("[^\r\n]+") do
        print(indent .. "    " .. DIM .. line .. RESET)
    end
end

local function withTraceback(value)
    local text = traceback(state.errorText(value), 2)
    local ownFrames = string.find(text, "\n\t[C]: in function 'xpcall'\n\t[string \"nebra:test\"]", 1, true)
    return state.errorText(ownFrames and string.sub(text, 1, ownFrames - 1) or text)
end

local function run(errors, fn, ...)
    local ok, err = xpcall(fn, withTraceback, ...)
    if not ok then errors[#errors + 1] = err end
    return ok
end

local function hasVarargCallback(fn)
    local position = 1
    local name = getupvalue(fn, position)
    while name do
        if string.find(name, "^__nebra_async_varargs") or string.find(name, "^__nebra_callback_argument") then return true end
        position = position + 1
        name = getupvalue(fn, position)
    end
    return false
end

local function callbackPosition(fn)
    if type(fn) ~= "function" then return nil end
    local info = getinfo(fn, "u")
    if info.isvararg then return hasVarargCallback(fn) and info.nparams + 1 or nil end
    if info.nparams > 0 and string.find(getlocal(fn, info.nparams), "^__done") then return info.nparams end
    return nil
end

local function start(errors, name, fn)
    local position = callbackPosition(fn)
    if not position then return { name = name, hasSucceeded = run(errors, fn) } end

    local call = { name = name, fn = fn, isWaiting = true, hasSucceeded = true }
    local function done(first, problem)
        call.isWaiting = false
        if call.isOver or not rawequal(first, state.asyncSteps) then return end
        call.hasSucceeded = false
        errors[#errors + 1] = state.errorText(problem)
    end
    state.asyncSteps[done] = true

    local arguments = { [position] = done }
    if not run(errors, fn, table.unpack(arguments, 1, position)) then
        call.isWaiting = false
        call.hasSucceeded = false
    end
    return call
end

local function finish(errors, call)
    call.isOver = true
    if call.isWaiting then
        local info = getinfo(call.fn, "S")
        errors[#errors + 1] = state.errorText(info.short_src .. ":" .. info.linedefined .. ": " .. call.name
            .. " did not finish: it is still waiting at an `await`")
        return false
    end
    return call.hasSucceeded
end

local function guarded(errors, body)
    state.exitCall = nil
    body()
    if state.exitCall and not string.find(table.concat(errors, "\n"), state.exitCall, 1, true) then
        errors[#errors + 1] = state.exitCall
    end
    state.exitCall = nil
end

local function recordFailure(name, errors)
    state.failed = state.failed + 1
    state.failures[#state.failures + 1] = { name = fullName(name), file = state.currentFile }
    printResult(RED, "✗", name, table.concat(errors, "\n"))
end

local function runTest(errors, fn)
    local isReady = true
    for _, group in ipairs(state.groups) do
        for _, hook in ipairs(group.beforeEach) do
            isReady = isReady and finish(errors, start(errors, "the beforeEach hook", hook))
        end
    end

    local calls = {}
    if isReady then calls[1] = start(errors, "the test", fn) end

    for depth = #state.groups, 1, -1 do
        for _, hook in ipairs(state.groups[depth].afterEach) do
            calls[#calls + 1] = start(errors, "the afterEach hook", hook)
        end
    end

    for _, call in ipairs(calls) do finish(errors, call) end
end

function M.test(name, fn)
    if not matchesFilter(fullName(name)) then return end
    if not state.quiet then printHeadings() end

    local errors = {}
    guarded(errors, function() runTest(errors, fn) end)
    if #errors > 0 then
        recordFailure(name, errors)
    else
        state.passed = state.passed + 1
        if not state.quiet then printResult(GREEN, "✓", name) end
    end
end

M.it = M.test

function M.skip(name, _fn)
    if not matchesFilter(fullName(name)) then return end
    state.skipped = state.skipped + 1
    if not state.quiet then printResult(YELLOW, "○", name .. DIM .. " (skipped)" .. RESET) end
end

function M.describe(name, fn)
    local depth = #state.groups
    state.groups[depth + 1] = newGroup(name)

    local errors = {}
    guarded(errors, function() finish(errors, start(errors, "the group", fn)) end)
    for i = #state.groups, depth + 1, -1 do state.groups[i] = nil end
    if #errors > 0 then recordFailure(name, errors) end
end

function M.beforeEach(fn)
    local hooks = currentGroup().beforeEach
    hooks[#hooks + 1] = fn
end

function M.afterEach(fn)
    local hooks = currentGroup().afterEach
    hooks[#hooks + 1] = fn
end

local function quoted(text)
    return (string.format("%q", text):gsub("\\\n", "\\n"))
end

local function textOf(key)
    local isReadable, text = pcall(tostring, key)
    return isReadable and text or state.errorText(key)
end

local function compareKeys(a, b)
    if type(a) == "number" and type(b) == "number" then return a < b end
    if type(a) ~= type(b) then return type(a) < type(b) end
    return textOf(a) < textOf(b)
end

local function sortedKeys(value)
    local keys = {}
    for key in next, value do keys[#keys + 1] = key end
    table.sort(keys, compareKeys)
    return keys
end

local function fmt(value, enclosing)
    if type(value) == "string" then return quoted(value) end
    if value ~= value then return "nan" end
    if type(value) ~= "table" then return tostring(value) end

    local metatable = getmetatable(value)
    if type(metatable) == "table" and metatable.__tostring ~= nil then return state.errorText(value) end

    enclosing = enclosing or {}
    if enclosing[value] then return "<contains itself>" end
    if next(value) == nil then return "{}" end
    if (enclosing.depth or 0) >= MAX_DEPTH then return "{ ... }" end

    enclosing[value] = true
    enclosing.depth = (enclosing.depth or 0) + 1
    local parts = {}
    local position = 1
    for _, key in ipairs(sortedKeys(value)) do
        if #parts == MAX_ENTRIES then
            parts[#parts + 1] = "..."
            break
        end

        local text = fmt(rawget(value, key), enclosing)
        if key == position then
            position = position + 1
        elseif type(key) == "string" and string.find(key, "^[%a_][%w_]*$") then
            text = key .. " = " .. text
        else
            text = "[" .. (type(key) == "string" and quoted(key) or textOf(key)) .. "] = " .. text
        end
        parts[#parts + 1] = text
    end
    enclosing[value] = nil
    enclosing.depth = enclosing.depth - 1

    return "{ " .. table.concat(parts, ", ") .. " }"
end

local function entriesOf(value)
    local metatable = getmetatable(value)
    if type(metatable) ~= "table" or rawget(metatable, "__pairs") == nil then return value end

    local entries = {}
    for key, entry in pairs(value) do entries[key] = entry end
    return entries
end

local function deepEqual(a, b, compared)
    if a == b then return true end
    if type(a) ~= "table" or type(b) ~= "table" then return false end

    compared = compared or {}
    compared[a] = compared[a] or {}
    if compared[a][b] then return true end
    compared[a][b] = true

    local left, right = entriesOf(a), entriesOf(b)
    for key, value in next, left do
        if not deepEqual(value, rawget(right, key), compared) then return false, key end
    end
    for key in next, right do
        if rawget(left, key) == nil then return false, key end
    end
    return true
end

local Assertion = {}
Assertion.__index = Assertion

function Assertion:toBe(other)
    if self.value ~= other then
        error("expected " .. fmt(self.value) .. " to be " .. fmt(other), 2)
    end
end

function Assertion:toNotBe(other)
    if self.value == other then
        error("expected " .. fmt(self.value) .. " not to be " .. fmt(other), 2)
    end
end

function Assertion:toEqual(other)
    local isEqual, key = deepEqual(self.value, other)
    if not isEqual then
        local place = key ~= nil and ", they differ at " .. fmt(key) or ""
        error("expected " .. fmt(self.value) .. " to equal " .. fmt(other) .. place, 2)
    end
end

function Assertion:toNotEqual(other)
    if deepEqual(self.value, other) then
        error("expected " .. fmt(self.value) .. " not to equal " .. fmt(other), 2)
    end
end

function Assertion:toBeNear(other, eps)
    eps = eps or 1e-9
    if type(self.value) ~= "number" or type(other) ~= "number" or type(eps) ~= "number" then
        error("toBeNear requires numbers", 2)
    end
    if self.value == other then return end
    local diff = self.value - other
    if diff < 0 then diff = -diff end
    if not (diff <= eps) then
        error(string.format("expected %s to be within %s of %s",
            fmt(self.value), fmt(eps), fmt(other)), 2)
    end
end

function Assertion:toBeTruthy()
    if not self.value then
        error("expected " .. fmt(self.value) .. " to be truthy", 2)
    end
end

function Assertion:toBeFalsy()
    if self.value then
        error("expected " .. fmt(self.value) .. " to be falsy", 2)
    end
end

function Assertion:toBeNil()
    if self.value ~= nil then
        error("expected nil, got " .. fmt(self.value), 2)
    end
end

function Assertion:toBeDefined()
    if self.value == nil then
        error("expected value to be defined", 2)
    end
end

function Assertion:toContain(needle)
    if type(self.value) == "string" then
        if not string.find(self.value, tostring(needle), 1, true) then
            error("expected " .. fmt(self.value) .. " to contain " .. fmt(needle), 2)
        end
    elseif type(self.value) == "table" then
        for _, v in pairs(self.value) do if v == needle then return end end
        error("expected table to contain " .. fmt(needle), 2)
    else
        error("toContain requires string or table", 2)
    end
end

function Assertion:toNotContain(needle)
    if type(self.value) == "string" then
        if string.find(self.value, tostring(needle), 1, true) then
            error("expected " .. fmt(self.value) .. " not to contain " .. fmt(needle), 2)
        end
    elseif type(self.value) == "table" then
        for _, v in pairs(self.value) do
            if v == needle then
                error("expected table not to contain " .. fmt(needle), 2)
            end
        end
    else
        error("toNotContain requires string or table", 2)
    end
end

function Assertion:toMatch(pattern)
    if type(self.value) ~= "string" then error("toMatch requires a string", 2) end
    local isPattern, position = pcall(string.find, self.value, pattern)
    if not isPattern then error("toMatch requires a Lua pattern: " .. state.errorText(position), 2) end
    if not position then
        error("expected " .. fmt(self.value) .. " to match " .. fmt(pattern), 2)
    end
end

local function lengthOf(value)
    return #value
end

function Assertion:toHaveLength(n)
    local hasLength, len = pcall(lengthOf, self.value)
    if not hasLength then error("toHaveLength requires a string or a list, got " .. fmt(self.value), 2) end
    if len ~= n then
        error("expected length " .. tostring(n) .. ", got " .. tostring(len), 2)
    end
end

local function isCallable(value)
    if type(value) == "function" then return true end
    local metatable = getMetatable(value)
    return metatable ~= nil and rawget(metatable, "__call") ~= nil
end

local function messageOf(problem)
    return problem.message ~= nil and state.errorText(problem.message) or nil
end

function Assertion:toThrow(expected)
    if not isCallable(self.value) then
        error("toThrow requires a function or a callable table, got " .. fmt(self.value), 2)
    end
    if expected ~= nil and type(expected) ~= "string" then
        error("toThrow requires the text the error contains, got " .. fmt(expected), 2)
    end
    local ok, err = pcall(self.value)
    if ok then error("expected function to throw", 2) end
    if expected == nil then return end

    local text = state.errorText(err)
    local isReadable, message = pcall(messageOf, err)
    if type(err) ~= "table" or not isReadable then message = nil end
    if string.find(text, expected, 1, true) or message and string.find(message, expected, 1, true) then return end

    local isInText = not message or string.find(text, message, 1, true)
    error("expected error to contain " .. fmt(expected) .. ", got " .. fmt(text)
        .. (isInText and "" or " with the message " .. fmt(message)), 2)
end

function M.expect(value)
    return setmetatable({ value = value }, Assertion)
end

function M.__start(options)
    if not options.colors then GREEN, RED, YELLOW, DIM, RESET = "", "", "", "", "" end
    state.filter = options.filter
    state.quiet = options.quiet
    state.errorText = options.errorText
    _G.__nebra_async_steps = state.asyncSteps

    os.exit = function(code)
        state.exitCall = "os.exit(" .. (code == nil and "" or tostring(code)) .. ") was called, which would have ended the test run"
        error(state.exitCall, 2)
    end
end

function M.__run_file(path, source)
    state.currentFile = source
    state.groups = { newGroup() }
    state.isFilePrinted = false
    if state.filter == "" and not state.quiet then printFileHeading() end

    local errors = {}
    guarded(errors, function() run(errors, dofile, path) end)
    state.groups = { newGroup() }
    if #errors > 0 then recordFailure("error outside of a test", errors) end
end

local function printFailures()
    print("")
    for _, failure in ipairs(state.failures) do
        print(RED .. "  • " .. failure.name .. RESET)
        print("    " .. DIM .. failure.file .. RESET)
    end
end

function M.__summary()
    if not state.quiet or state.failed > 0 then
        print("")
        print("-----------------------------------------")
    end

    local skipped = state.skipped > 0 and " (" .. state.skipped .. " skipped)" or ""
    local total = state.passed + state.failed
    if state.failed > 0 then
        print(RED .. "✗ " .. state.failed .. " failed" .. RESET .. ", " .. GREEN .. state.passed .. " passed" .. RESET
            .. " (" .. total .. " total)" .. (state.skipped > 0 and ", " .. YELLOW .. state.skipped .. " skipped" .. RESET or ""))
        printFailures()
    elseif total > 0 then
        print(GREEN .. "✓ all " .. state.passed .. " test(s) passed" .. RESET .. skipped)
    elseif state.skipped > 0 then
        print(YELLOW .. "○ no test was run" .. RESET .. skipped)
    elseif state.filter ~= "" then
        print(RED .. "✗ no test matches " .. quoted(state.filter) .. RESET)
    else
        print(RED .. "✗ the test files contain no tests" .. RESET)
    end

    return state.failed == 0 and total + state.skipped > 0
end

return M
