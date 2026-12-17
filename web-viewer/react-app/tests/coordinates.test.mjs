import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { test } from 'node:test'

const source = await readFile(new URL('../src/utils/coordinates.js', import.meta.url), 'utf8')
const { gameToMapCoords, mapToGameCoords } = await import(
  `data:text/javascript;base64,${Buffer.from(source).toString('base64')}`
)

const ets2TileMapInfo = {
  projection: {
    type: 'lambert_conic',
    standard_parallel_1: 37,
    standard_parallel_2: 65,
    map_origin: [50, 15],
    map_offset: [16660, 4150],
    map_factor: [-0.000171570879, 0.000172924149],
    use_ets2_uk_scale: true,
  },
}

test('maps Iceland without the UK rescale', () => {
  const [lon, lat] = gameToMapCoords(-73762.88, -99867.31, ets2TileMapInfo)

  assert.ok(Math.abs(lon - -22.534) < 0.01)
  assert.ok(Math.abs(lat - 64.054) < 0.01)
})

test('keeps the UK rescale for Edinburgh and Kirkwall but not for Shetland and the Faroes', () => {
  const noScaleInfo = { projection: { ...ets2TileMapInfo.projection, use_ets2_uk_scale: false } }
  const shift = (gameX, gameZ) => {
    const [a, b] = gameToMapCoords(gameX, gameZ, ets2TileMapInfo)
    const [c, d] = gameToMapCoords(gameX, gameZ, noScaleInfo)
    return Math.hypot(a - c, b - d)
  }

  assert.ok(shift(-45401, -47890) > 1, 'Edinburgh')
  assert.ok(shift(16660 - 55340, 4150 - 74089) > 1, 'Kirkwall')
  assert.equal(shift(16660 - 47801, 4150 - 9656), 0, 'Calais stays continental')
  assert.equal(shift(16660 - 46000, 4150 - 80500), 0, 'Shetland')
  assert.equal(shift(16660 - 68259, 4150 - 85854), 0, 'Tórshavn')
})

test('map and game coordinates round-trip inside and outside the UK zone', () => {
  for (const gamePoint of [[-73762.88, -99867.31], [-45401, -47890], [20000, 10000]]) {
    const mapPoint = gameToMapCoords(...gamePoint, ets2TileMapInfo)
    const roundTrip = mapToGameCoords(...mapPoint, ets2TileMapInfo)

    assert.ok(Math.abs(roundTrip[0] - gamePoint[0]) < 0.01, `x for ${gamePoint}`)
    assert.ok(Math.abs(roundTrip[1] - gamePoint[1]) < 0.01, `z for ${gamePoint}`)
  }
})
