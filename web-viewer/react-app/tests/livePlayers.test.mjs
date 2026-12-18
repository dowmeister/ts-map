import assert from 'node:assert/strict'
import { test } from 'node:test'
import { EMPTY_PLAYERS, subscribeToLivePlayers } from '../src/utils/livePlayers.mjs'

const mapInfo = {
  projection: {
    type: 'linear',
    map_origin: [0, 0],
    map_offset: [0, 0],
    map_factor: [1, 1],
  },
}

class FakeSocket {
  handlers = new Map()
  sent = []

  on(event, handler) { this.handlers.set(event, handler) }
  off(event, handler) {
    if (this.handlers.get(event) === handler) this.handlers.delete(event)
  }
  emit(event, data) { this.sent.push([event, data]) }
  receive(event, data) { this.handlers.get(event)?.(data) }
}

const point = (x, z) => ({
  type: 'Feature',
  geometry: { type: 'Point', coordinates: [x, z] },
  properties: {},
})
const waitForFlush = () => new Promise(resolve => setTimeout(resolve, 300))

test('subscribes by map, projects valid positions and reconciles updates with the snapshot', async () => {
  const socket = new FakeSocket()
  const results = []
  const unsubscribe = subscribeToLivePlayers(socket, 'ets2', mapInfo, data => results.push(data))
  try {
    socket.receive('connect')
    assert.deepEqual(socket.sent, [['getAllPlayers', { map: 'ets2' }]])
    socket.receive('playerStatusUpdate', { user_id: 1, map: 'ets2', position: { x: 3, z: 4 } })
    socket.receive('playerDisconnected', { id: 2 })
    socket.receive('getAllPlayersResult', {
      1: { map: 'ets2', position: { x: 1, z: 2 } },
      2: { map: 'ets2', position: { x: 5, z: 6 } },
      3: { map: 'ats', position: { x: 7, z: 8 } },
      4: { position: { x: null, z: 9 } },
    })
    assert.deepEqual(results.at(-1).features, [point(3, 4)])

    socket.receive('playerStatusUpdate', { user_id: 1, map: 'ats', position: { x: 9, z: 9 } })
    socket.receive('playerStatusUpdate', { user_id: 5, map: 'ets2', position: { x: 6, z: 7 } })
    await waitForFlush()
    assert.deepEqual(results.at(-1).features, [point(6, 7)])

    socket.receive('playerDisconnected', { id: 5 })
    await waitForFlush()
    assert.deepEqual(results.at(-1), EMPTY_PLAYERS)
  } finally {
    unsubscribe()
  }
})

test('clears stale positions on disconnect and requests a fresh snapshot after reconnecting', () => {
  const socket = new FakeSocket()
  const results = []
  const unsubscribe = subscribeToLivePlayers(socket, 'promods', mapInfo, data => results.push(data))
  socket.receive('connect')
  socket.receive('getAllPlayersResult', { 1: { position: { x: 2, z: 3 } } })
  assert.deepEqual(results.at(-1).features, [point(2, 3)])
  socket.receive('disconnect')
  assert.deepEqual(results.at(-1), EMPTY_PLAYERS)
  socket.receive('connect')
  assert.deepEqual(socket.sent, [
    ['getAllPlayers', { map: 'promods' }],
    ['getAllPlayers', { map: 'promods' }],
  ])
  unsubscribe()
  assert.equal(socket.handlers.size, 0)
})
