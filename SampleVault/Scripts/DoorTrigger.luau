--!strict
-- A tiny Roblox example to show off Luau highlighting, folding and autocomplete.
local Players = game:GetService("Players")
local TweenService = game:GetService("TweenService")

type DoorState = "Open" | "Closed"

local door = workspace:WaitForChild("Door") :: BasePart
local state: DoorState = "Closed"

local function setDoor(open: boolean)
    local goal = { Transparency = if open then 0.8 else 0 }
    TweenService:Create(door, TweenInfo.new(0.4), goal):Play()
    state = if open then "Open" else "Closed"
end

door.Touched:Connect(function(hit)
    local player = Players:GetPlayerFromCharacter(hit.Parent)
    if player and state == "Closed" then
        print(`{player.Name} opened the door`)
        setDoor(true)
        task.delay(3, setDoor, false)
    end
end)
