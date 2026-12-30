local version, sinh, cosh, tanh, scale, exponentOf = ...
local collectgarbage, error, load, next, rawlen, select, tonumber, type = collectgarbage, error, load, next, rawlen, select, tonumber, type
local math, package, string, table = math, package, string, table
local infinity = math.huge

local function numberOf(value, position, name, depth)
    local number = tonumber(value)
    if number == nil then
        error("bad argument #" .. position .. " to '" .. name .. "' (number expected, got " .. type(value) .. ")", 3 + (depth or 0))
    end
    return number
end

local function provide(library, functions)
    for name, value in next, functions do library[name] = value end
end

provide(math, {
    pow = function(base, exponent) return numberOf(base, 1, "pow") ^ numberOf(exponent, 2, "pow") end,
    atan2 = function(y, x) return math.atan(numberOf(y, 1, "atan2"), numberOf(x, 2, "atan2")) end,
    sinh = function(value) return sinh(numberOf(value, 1, "sinh")) end,
    cosh = function(value) return cosh(numberOf(value, 1, "cosh")) end,
    tanh = function(value) return tanh(numberOf(value, 1, "tanh")) end,
    ldexp = function(fraction, exponent) return scale(numberOf(fraction, 1, "ldexp"), numberOf(exponent, 2, "ldexp")) end,
    frexp = function(value)
        local number = numberOf(value, 1, "frexp")
        if number == 0 or number ~= number or number == infinity or number == -infinity then return number, 0 end
        local exponent = exponentOf(number) + 1
        return scale(number, -exponent), exponent
    end,
})

if version ~= "5.2" then
    unpack = table.unpack
    loadstring = function(text, name) return load(text, name) end
    gcinfo = function() return math.floor(collectgarbage("count")) end
    package.loaders = package.searchers
    math.log10 = function(value) return math.log(numberOf(value, 1, "log10"), 10) end
    provide(table, {
        getn = function(list) return rawlen(list) end,
        maxn = function(list)
            local largest = 0
            for key in next, list do
                if type(key) == "number" and key > largest then largest = key end
            end
            return largest
        end,
        foreach = function(entries, visit)
            for key, value in next, entries do
                local result = visit(key, value)
                if result ~= nil then return result end
            end
        end,
        foreachi = function(list, visit)
            for index = 1, rawlen(list) do
                local result = visit(index, list[index])
                if result ~= nil then return result end
            end
        end,
    })
end

if version == "5.1" then
    math.mod = math.fmod
    string.gfind = string.gmatch
    return
end

local lowBits = 0xffffffff
local signBit = 0x80000000
local rounding = 0x1.8p52

local function bitsOf(value, position, name)
    local number = numberOf(value, position, name, 1)
    if math.type(number) == "float" then number = math.tointeger(number + rounding) or 0 end
    return number & lowBits
end

local function unsigned(bits) return bits & lowBits end

local function signed(bits)
    bits = bits & lowBits
    return bits >= signBit and bits - lowBits - 1 or bits
end

local function combine(name, initial, operation, result)
    return function(...)
        local bits = initial
        for position = 1, select("#", ...) do
            bits = operation(bits, bitsOf((select(position, ...)), position, name))
        end
        return result(bits)
    end
end

local function both(left, right) return left & right end
local function either(left, right) return left | right end
local function different(left, right) return left ~ right end
local function rotated(bits, count) return bits << count | bits >> 32 - count end

if version == "jit" then
    local function shift(name, operation)
        return function(value, count) return signed(operation(bitsOf(value, 1, name), bitsOf(count, 2, name) & 31)) end
    end

    bit = {
        tobit = function(value) return signed(bitsOf(value, 1, "tobit")) end,
        tohex = function(value, digits)
            local count = digits == nil and 8 or signed(bitsOf(digits, 2, "tohex"))
            local text = string.format(count < 0 and "%08X" or "%08x", bitsOf(value, 1, "tohex"))
            local size = math.abs(count)
            return string.rep("0", size - 8) .. text:sub(math.max(9 - size, 1))
        end,
        bnot = function(value) return signed(~bitsOf(value, 1, "bnot")) end,
        band = combine("band", lowBits, both, signed),
        bor = combine("bor", 0, either, signed),
        bxor = combine("bxor", 0, different, signed),
        lshift = shift("lshift", function(bits, count) return bits << count end),
        rshift = shift("rshift", function(bits, count) return bits >> count end),
        arshift = shift("arshift", function(bits, count) return signed(bits) // (1 << count) end),
        rol = shift("rol", rotated),
        ror = shift("ror", function(bits, count) return rotated(bits, 32 - count) end),
        bswap = function(value) return signed((string.unpack("<I4", string.pack(">I4", bitsOf(value, 1, "bswap"))))) end,
    }
    package.loaded.bit = bit
    return
end

local function shift(name, operation)
    return function(value, count)
        return unsigned(operation(bitsOf(value, 1, name), math.floor(numberOf(count, 2, name))))
    end
end

local function fieldAt(position, name, field, width)
    local first = math.floor(numberOf(field, position, name, 1))
    local size = width == nil and 1 or math.floor(numberOf(width, position + 1, name, 1))
    if first < 0 then error("bad argument #" .. position .. " to '" .. name .. "' (field cannot be negative)", 3) end
    if size < 1 then error("bad argument #" .. position + 1 .. " to '" .. name .. "' (width must be positive)", 3) end
    if first + size > 32 then error("trying to access non-existent bits", 3) end
    return first, (1 << size) - 1
end

bit32 = {
    band = combine("band", lowBits, both, unsigned),
    bor = combine("bor", 0, either, unsigned),
    bxor = combine("bxor", 0, different, unsigned),
    btest = combine("btest", lowBits, both, function(bits) return bits ~= 0 end),
    bnot = function(value) return unsigned(~bitsOf(value, 1, "bnot")) end,
    lshift = shift("lshift", function(bits, count) return bits << count end),
    rshift = shift("rshift", function(bits, count) return bits >> count end),
    arshift = shift("arshift", function(bits, count)
        if count < 0 or bits < signBit then return bits >> count end
        return bits >> count | ~(lowBits >> count)
    end),
    lrotate = shift("lrotate", function(bits, count) return rotated(bits, count & 31) end),
    rrotate = shift("rrotate", function(bits, count) return rotated(bits, -count & 31) end),
    extract = function(value, field, width)
        local first, mask = fieldAt(2, "extract", field, width)
        return bitsOf(value, 1, "extract") >> first & mask
    end,
    replace = function(value, replacement, field, width)
        local first, mask = fieldAt(3, "replace", field, width)
        return bitsOf(value, 1, "replace") & ~(mask << first) | (bitsOf(replacement, 2, "replace") & mask) << first
    end,
}
package.loaded.bit32 = bit32
