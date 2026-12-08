-- Plain Lua inventory module. Try: type "for" and pick a snippet, or "string." for members.
local Inventory = {}
Inventory.__index = Inventory

function Inventory.new(capacity)
    return setmetatable({ items = {}, capacity = capacity or 10 }, Inventory)
end

function Inventory:add(item, count)
    count = count or 1
    local current = self.items[item] or 0
    if current + count > self.capacity then
        return false, string.format("No room for %d x %s", count, item)
    end
    self.items[item] = current + count
    return true
end

return Inventory
