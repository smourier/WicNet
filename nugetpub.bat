rem nuget push WicNetCore\bin\release\*.nupkg -Source https://api.nuget.org/v3/index.json -SkipDuplicate
gh workflow run publish.yml --repo smourier/WicNet -f publish=true
