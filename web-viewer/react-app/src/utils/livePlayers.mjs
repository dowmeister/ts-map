import { gameToMapCoords } from './coordinates.js'

export const EMPTY_PLAYERS = { type: 'FeatureCollection', features: [] }

export function subscribeToLivePlayers(socket, game, tileMapInfo, onChange) {
  const players = new Map()
  const pending = new Map()
  let awaitingSnapshot = true

  function publish() {
    const features = []
    for (const position of players.values()) {
      const coordinates = gameToMapCoords(position.x, position.z, tileMapInfo)
      if (!coordinates.every(Number.isFinite)) continue
      features.push({
        type: 'Feature',
        geometry: { type: 'Point', coordinates },
        properties: {},
      })
    }
    onChange({ type: 'FeatureCollection', features })
  }

  function applyPending() {
    if (awaitingSnapshot || pending.size === 0) return
    for (const [id, position] of pending) {
      if (position) players.set(id, position)
      else players.delete(id)
    }
    pending.clear()
    publish()
  }

  function positionFor(player) {
    const position = player?.position
    if (player?.map != null && player.map !== game) return null
    if (!Number.isFinite(position?.x) || !Number.isFinite(position?.z)) return null
    return { x: position.x, z: position.z }
  }

  function onConnect() {
    players.clear()
    pending.clear()
    awaitingSnapshot = true
    onChange(EMPTY_PLAYERS)
    socket.emit('getAllPlayers', { map: game })
  }

  function onSnapshot(snapshot) {
    if (!snapshot || typeof snapshot !== 'object' || Array.isArray(snapshot)) {
      console.error('Invalid live player snapshot')
      return
    }
    players.clear()
    for (const [id, player] of Object.entries(snapshot)) {
      const position = positionFor(player)
      if (position) players.set(id, position)
    }
    awaitingSnapshot = false
    if (pending.size) applyPending()
    else publish()
  }

  function onUpdate(player) {
    if (player?.user_id == null) return
    pending.set(String(player.user_id), positionFor(player))
  }

  function onPlayerDisconnected(player) {
    if (player?.id == null) return
    pending.set(String(player.id), null)
  }

  function onDisconnect() {
    players.clear()
    pending.clear()
    awaitingSnapshot = true
    onChange(EMPTY_PLAYERS)
  }

  function onError(error) {
    console.error('Live player connection failed:', error)
  }

  socket.on('connect', onConnect)
  socket.on('getAllPlayersResult', onSnapshot)
  socket.on('playerStatusUpdate', onUpdate)
  socket.on('playerDisconnected', onPlayerDisconnected)
  socket.on('disconnect', onDisconnect)
  socket.on('connect_error', onError)
  const interval = setInterval(applyPending, 250)

  return () => {
    clearInterval(interval)
    socket.off('connect', onConnect)
    socket.off('getAllPlayersResult', onSnapshot)
    socket.off('playerStatusUpdate', onUpdate)
    socket.off('playerDisconnected', onPlayerDisconnected)
    socket.off('disconnect', onDisconnect)
    socket.off('connect_error', onError)
  }
}
